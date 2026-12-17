using BeaverBuddies.Util;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using BeaverBuddies.Events;
using BeaverBuddies.IO;
using Timberborn.Autosaving;
using Timberborn.CoreUI;
using Timberborn.GameSaveRepositorySystem;
using Timberborn.GameSaveRepositorySystemUI;
using Timberborn.GameSaveRuntimeSystem;
using Timberborn.GameSaveRuntimeSystemUI;
using Timberborn.InputSystem;
using Timberborn.Localization;
using Timberborn.SaveSystem;
using Timberborn.SceneLoading;
using Timberborn.SettlementNameSystem;
using Timberborn.SingletonSystem;
using Timberborn.TickSystem;
using UnityEngine;
using static Timberborn.GameSaveRuntimeSystem.GameSaver;

namespace BeaverBuddies.Connect
{
    public class RehostingService
    {
        private readonly AutosaveNameService _autosaveNameService;
        private readonly GameSaver _gameSaver;
        private readonly GameSaveRepository _gameSaveRepository;
        private readonly SettlementReferenceService _settlementReferenceService;
        private readonly ValidatingGameLoader _validatingGameLoader;
        private readonly DialogBoxShower _dialogBoxShower;


        public RehostingService(
            AutosaveNameService autosaveNameService, 
            GameSaver gameSaver, 
            GameSaveRepository gameSaveRepository,
            SettlementReferenceService settlementReferenceService,
            ValidatingGameLoader validatingGameLoader,
            DialogBoxShower dialogBoxShower
        ) 
        {
            _autosaveNameService = autosaveNameService;
            _gameSaver = gameSaver;
            _gameSaveRepository = gameSaveRepository;
            _settlementReferenceService = settlementReferenceService;
            _validatingGameLoader = validatingGameLoader;
            _dialogBoxShower = dialogBoxShower;
        }

        // TODO: Should probably check IEnumerable<IAutosaveBlocker> autosaveBlockers
        // that Autosaver uses, both here and in general when a client joins to avoid
        // saving when it could corrupt things. Hopefully the save would fail if
        // there's a real issue, rather than corrupting, but I don't know...
        public bool SaveRehostFile(Action<SaveReference> callback, bool waitUntilAccessible)
        {
            if (waitUntilAccessible)
            {
                Action<SaveReference> originalCallback = callback;
                callback = saveReference =>
                {
                    // Run on next frame because the GameSaver doesn't release its
                    // handle on the save stream until the method finishes executing
                    // i.e. after the callback has run.
                    var mono = ServerHostingUtils.GetMonoBehaviour(_settlementReferenceService._sceneLoader);
                    TimeoutUtils.RunAfterFrames(mono, () =>
                    {
                        originalCallback(saveReference);
                    });
                };
            }
            SettlementReference settlementReference = _settlementReferenceService.SettlementReference;
            string saveName = _autosaveNameService.Timestamp().Replace(",", "") + " Rehost";
            SaveReference saveReference = new SaveReference(saveName, settlementReference);
            try
            {
                _gameSaver.SaveInstantlySkippingNameValidation(saveReference, () =>
                {
                    callback(saveReference);
                });
            }
            catch (GameSaverException ex)
            {
                Plugin.LogError($"Error occured while saving: {ex.InnerException}");
                _gameSaveRepository.DeleteSaveSafely(saveReference);
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogError($"Failed to rehost: {ex}");
                return false;
            }
            return true;
        }

        public bool RehostGame()
        {
            return SaveRehostFile(LoadGame, true);
        }

        public void LoadGame(SaveReference saveReference)
        {
            ServerHostingUtils.LoadIfSaveValidAndHost(_validatingGameLoader, _dialogBoxShower, saveReference);
        }

        private DialogBox _clientWaitBox;

        public void ShowClientPopup(IReplayContext context)
        {
            // The desync event can arrive twice (local + echoed by the host).
            if (_clientWaitBox != null) return;
            _clientWaitBox = _dialogBoxShower.Create()
                .SetMessage("Host Desync, awaiting new state from host")
                .SetDefaultCancelButton("Cancel")
                .Show();
        }

        public void CloseClientPopup()
        {
            if (_clientWaitBox != null)
            {
                _clientWaitBox.Close();
                _clientWaitBox = null;
            }
        }

        /**
         * Host: resyncs every client without disconnecting. Saves the game,
         * sends the save to all clients (ResyncLoadEvent), and reloads it
         * locally with the same seed the clients will use. Ticking is held
         * until every client acknowledges (see ResyncState).
         */
        public void ResyncAllClients(IReplayContext context)
        {
            if (ResyncState.HostResyncInProgress) return;
            if (!(EventIO.Get() is ServerEventIO server)) return;
            ResyncState.HostResyncInProgress = true;

            ReplayService replayService = context.GetSingleton<ReplayService>();
            replayService.FinishFullTickIfNeededAndThen(() =>
            {
                bool saved = SaveRehostFile(saveReference =>
                {
                    byte[] mapBytes = ServerHostingUtils.GetMapBtyes(_gameSaveRepository, saveReference);
                    int clients = server.NetBase?.GetConnectedClients().Count ?? 0;
                    Plugin.Log($"Resync: sending {mapBytes.Length}-byte save to {clients} client(s)");

                    replayService.SendControlEventNow(new ResyncLoadEvent()
                    {
                        mapBase64 = Convert.ToBase64String(mapBytes),
                    });

                    // Events from clients on the old timeline are now meaningless.
                    server.NetBase?.ClearReceivedEvents();
                    ResyncState.PendingClientAcks = clients;
                    if (clients == 0) ResyncState.HostResyncInProgress = false;
                    ResyncState.BeginResyncLoad();

                    // Same as the initial host load: seed, then load.
                    DeterminismService.InitGameStartState(mapBytes);
                    _validatingGameLoader._gameSceneLoader.StartSaveGame(saveReference);
                }, true);

                if (!saved)
                {
                    ResyncState.HostResyncInProgress = false;
                    _dialogBoxShower.Create()
                        .SetLocalizedMessage("BeaverBuddies.ClientDesynced.FailedToRehostMessage")
                        .Show();
                }
            });
        }

        /** Client: reloads the host's save for a resync. */
        public void LoadResyncMap(byte[] mapBytes)
        {
            ClientConnectionService.LoadMapBytes(_gameSaveRepository, _validatingGameLoader._gameSceneLoader, mapBytes);
        }
    }
}
