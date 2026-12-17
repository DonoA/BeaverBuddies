using BeaverBuddies.Connect;
using BeaverBuddies.IO;
using BeaverBuddies.Reporting;
using BeaverBuddies.Util;
using System;
using System.Threading.Tasks;
using Timberborn.CoreUI;
using Timberborn.GameSaveRepositorySystem;
using Timberborn.GameSaveRepositorySystemUI;
using Timberborn.GameSaveRuntimeSystem;
using Timberborn.Localization;
using Timberborn.Versioning;
using Timberborn.WebNavigation;
using UnityEngine.UIElements;

namespace BeaverBuddies.Events
{
    [Serializable]
    public class InitializeClientEvent : ReplayEvent
    {
        public string serverModVersion;
        public string serverGameVersion;
        //public string mapName;
        public bool isDebugMode;

        public override void Replay(IReplayContext context)
        {
            //context.GetSingleton<ReplayService>().SetServerMapName(mapName);
            string warningMessage = null;
            if (serverGameVersion != GameVersions.CurrentVersion.ToString())
            {
                warningMessage = $"Warning! Server Timberborn version ({serverGameVersion}) does not match client Timberborn version ({GameVersions.CurrentVersion}).\n" +
                    $"Please ensure that you are running the same version of the game.";
            } else if (serverModVersion != Plugin.Version)
            {
                warningMessage = $"Warning! Server mod version ({serverModVersion}) does not match client mod version ({Plugin.Version}).\n" +
                    $"Please ensure that you are running the same version of the {Plugin.ID} mod.";
            } else if (isDebugMode != Settings.Debug)
            {
                // TODO: Should debug mode just come from the server?
                // Could be a bit tricky, since it must come before load
                warningMessage = $"Warning! Server debug mode ({isDebugMode}) does not match client debug mode ({Settings.Debug}).\n" +
                    $"Please update your config files to be in or not in debug mode.";
            }
            if (warningMessage != null)
            {
                Plugin.LogWarning(warningMessage);
                context.GetSingleton<DialogBoxShower>().Create().SetMessage(warningMessage).Show();
            }
        }

        public static InitializeClientEvent Create()
        {
            InitializeClientEvent message = new InitializeClientEvent()
            {
                serverModVersion = Plugin.Version,
                serverGameVersion = GameVersions.CurrentVersion.ToString(),
                isDebugMode = Settings.Debug,
                //mapName = mapName,
            };
            return message;
        }
    }
    
    /**
     * Sent by the host to resync all clients: carries the host's current
     * save, which every client reloads with the same seed as the host (the
     * same way they loaded it on joining), replacing the diverged world.
     * See ResyncState for the full protocol.
     */
    [Serializable]
    public class ResyncLoadEvent : ReplayEvent
    {
        public string mapBase64;

        public override bool IsControlEvent => true;

        public override void Replay(IReplayContext context)
        {
            // The host sends this directly and has already reloaded itself.
            if (!(EventIO.Get() is ClientEventIO client)) return;

            Plugin.Log("Resync: received host save; reloading");
            RehostingService rehostingService = context.GetSingleton<RehostingService>();
            rehostingService.CloseClientPopup();
            byte[] mapBytes = Convert.FromBase64String(mapBase64);

            // Anything still queued belongs to the old timeline.
            client.NetBase?.ClearReceivedEvents();
            ResyncState.ClientLoadingResync = true;
            ResyncState.BeginResyncLoad();
            rehostingService.LoadResyncMap(mapBytes);
        }

        public override string ToActionString()
        {
            return "Resyncing all clients to the host's save";
        }
    }

    /**
     * Sent by a client once it has finished reloading for a resync. The
     * host holds ticking until every client has acknowledged.
     */
    [Serializable]
    public class ClientResyncedEvent : ReplayEvent
    {
        public override bool IsControlEvent => true;

        public override void Replay(IReplayContext context)
        {
            context.GetSingleton<ReplayService>().OnClientResynced();
        }
    }

    [Serializable]
    public class ClientDesyncedEvent : ReplayEvent
    {
        public string desyncID;
        public string desyncTrace;

        public override bool IsControlEvent => true;

        private void ConfirmConsent(IReplayContext context, Action confirmCallback)
        {
            Settings settings = context.GetSingleton<Settings>();

            // If they've already consented, just skip the dialog
            if (settings.ReportingConsent.Value)
            {
                confirmCallback();
                return;
            }
            var shower = context.GetSingleton<DialogBoxShower>();
            ILoc _loc = shower._loc;
            shower.Create()
                .SetLocalizedMessage("BeaverBuddies.ClientDesynced.ConsentMessage")
                .SetConfirmButton(() =>
                {
                    // Save the consent to the config
                    settings.ReportingConsent.SetValue(true);
                    confirmCallback();
                }, _loc.T("BeaverBuddies.ClientDesynced.ConsentAgreement"))
                .SetDefaultCancelButton()
                .Show();
        }

        private void PostDesync(IReplayContext context, Action<string> callback)
        {
            ReplayService replayService = context.GetSingleton<ReplayService>();
            ReportingService reportingService = context.GetSingleton<ReportingService>();
            RehostingService rehostingService = context.GetSingleton<RehostingService>();
            GameSaveRepository repository = context.GetSingleton<GameSaveRepository>();
            var shower = context.GetSingleton<DialogBoxShower>();
            ILoc _loc = shower._loc;
            string ioType = EventIO.Get()?.GetType().Name;
            string mapName = replayService.ServerMapName;
            Action<Task<bool>> onPost = (success) =>
            {
                if (success.Result)
                {
                    callback("BeaverBuddies.ClientDesynced.ReportSuccess");
                }
                else
                {
                    callback("BeaverBuddies.ClientDesynced.ReportFailed");
                }
            };

            string versionInfo = $"BeaverBuddies: {Plugin.Version}; Timberborn: {GameVersions.CurrentVersion}";

            if (!rehostingService.SaveRehostFile(saveReference =>
            {
                byte[] mapBytes = ServerHostingUtils.GetMapBtyes(repository, saveReference);
                reportingService.PostDesync(desyncID, desyncTrace, ioType, mapName, versionInfo, mapBytes).ContinueWith(onPost);
            }, true))
            {
                _ = reportingService.PostDesync(desyncID, desyncTrace, ioType, mapName, versionInfo, null).ContinueWith(onPost);
            };
        }

        private void TurnOnTracing(Action<string> callback)
        {
            Settings.TemporarilyDebug = true;
            callback("BeaverBuddies.ClientDesynced.TracingEnabled");
        }

        public override void Replay(IReplayContext context)
        {
            Autotest.AutotestGameService.NotifyDesync(desyncID, desyncTrace);
            context.GetSingleton<ReplayService>().SetTargetSpeed(0);
            bool isHost = EventIO.Get() is ServerEventIO;
            if (isHost)
            {
                ServerDesync(context);
            }
            else
            {
                ClientDesync(context);
            }
        }

        public override string ToActionString()
        {
            return "Alerting users of desync";
        }

        private void ServerDesync(IReplayContext context)
        {
            // Several clients may report the same desync; one resync covers all.
            if (ResyncState.HostResyncInProgress) return;

            ReportingService reportingService = context.GetSingleton<ReportingService>();
            RehostingService rehostingService = context.GetSingleton<RehostingService>();
            var shower = context.GetSingleton<DialogBoxShower>();
            ILoc _loc = shower._loc;
            Button infoButton = null;

            Action<string> infoCallback = (message) =>
            {
                if (infoButton != null)
                {
                    infoButton.text = _loc.T(message);
                }
            };
            Action bugReportAction = () =>
            {
                if (Settings.Debug)
                {
                    ConfirmConsent(context, () =>
                    {
                        infoButton?.SetEnabled(false);
                        PostDesync(context, infoCallback);
                    });
                }
                else
                {
                    infoButton?.SetEnabled(false);
                    TurnOnTracing(infoCallback);
                }
            };
            Action reconnectAction = () =>
            {
                // Instead of a full rehost (everyone reconnects), send the
                // host's save to all clients and reload in place.
                rehostingService.ResyncAllClients(context);
            };

            string bugReportMessageKey = Settings.Debug
                ? "BeaverBuddies.ClientDesynced.PostBugReportButton"
                : "BeaverBuddies.ClientDesynced.EnableTracing";

            var builder = shower.Create().SetMessage("Client desynced");
            if (reportingService.HasAccessToken)
            {
                // Only show the bug report button if we have the ability to post it
                builder.SetInfoButton(bugReportAction, _loc.T(bugReportMessageKey));
            }
            DialogBox box = builder.SetConfirmButton(reconnectAction, "Resync All Clients")
                .SetDefaultCancelButton()
                .Show();
            infoButton = box.GetPanel().Q<Button>("InfoButton");
        }

        private void ClientDesync(IReplayContext context)
        {
            // Every client (not just the one that desynced) will be reloaded,
            // so all stop playing world events until the resync arrives.
            ReplayService replayService = context.GetSingleton<ReplayService>();
            replayService.SetTargetSpeed(0);
            replayService.EnterAwaitingResync();
            context.GetSingleton<RehostingService>().ShowClientPopup(context);
        }
    }
}
