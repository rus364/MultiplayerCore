using BGNet.Core.GameLift;
using IgnoranceCore;
using MultiplayerCore.Objects;
using SiraUtil.Affinity;
using SiraUtil.Logging;

// ReSharper disable RedundantAssignment
// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable InconsistentNaming

namespace MultiplayerCore.Patchers
{
    public class NetworkConfigPatcher : IAffinity
    {
        public const int OfficialMaxPartySize = 5;

        public string? GraphUrl { get; set; }
        public string? MasterServerStatusUrl { get; set; }
        public string? QuickPlaySetupUrl { get; set; }
        public int? MaxPartySize { get; set; }
        public int? DiscoveryPort { get; set; }
        public int? PartyPort { get; set; }
        public int? MultiplayerPort { get; set; }
        /// <summary>
        /// Use the plain ENet transport for the selected custom server only.
        /// </summary>
        public bool DisableSsl { get; set; } = false;

        public bool IsOverridingApi => GraphUrl != null;

        private readonly SiraLog _logger;

        internal NetworkConfigPatcher(
            IGameLiftPlayerSessionProvider sessions, SiraLog logger)
        {
            _logger = logger;
            if (sessions is CustomPlayerSessionProvider custom)
                custom.Server = this;
            else
                _logger.Error("MultiplayerCore session provider is missing");
        }

        /// <summary>
        /// Override official servers with a custom API server.
        /// </summary>
        public void UseCustomApiServer(string graphUrl, string? statusUrl, int? maxPartySize = null,
            string? quickPlaySetupUrl = null, bool disableSsl = true)
        {
            statusUrl ??= graphUrl.TrimEnd('/') + "/status";
            quickPlaySetupUrl ??= statusUrl.TrimEnd('/') + "/mp_override.json";

            _logger.Debug($"Overriding multiplayer API server (graphUrl={graphUrl}, statusUrl={statusUrl}, " +
                          $"maxPartySize={maxPartySize}, quickPlaySetupUrl={quickPlaySetupUrl})");

            GraphUrl = graphUrl;
            MasterServerStatusUrl = statusUrl;
            MaxPartySize = maxPartySize;
            QuickPlaySetupUrl = quickPlaySetupUrl;
            DisableSsl = disableSsl;
        }

        /// <summary>
        /// Use the official API server and disable any network overrides.
        /// </summary>
        public void UseOfficialServer()
        {
            _logger.Debug($"Removed multiplayer API server override");

            GraphUrl = null;
            MasterServerStatusUrl = null;
            MaxPartySize = null;
            QuickPlaySetupUrl = null;
            DisableSsl = false;
        }

        private static readonly System.Net.Http.HttpClient Reader =
            new(new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = System.TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 262144 };

        [AffinityPrefix]
        [AffinityPatch(typeof(MultiplayerStatusModel), "GetMultiplayerStatusAsyncInternal")]
        private bool ReadServerStatus(ref System.Threading.Tasks.Task<MultiplayerStatusData> __result)
        {
            if (!IsOverridingApi || MasterServerStatusUrl == null) return true;
            __result = ReadStatusAsync(MasterServerStatusUrl);
            return false;
        }

        private static async System.Threading.Tasks.Task<MultiplayerStatusData> ReadStatusAsync(string url)
        {
            var json = await Reader.GetStringAsync(url);
            var data = Newtonsoft.Json.JsonConvert.DeserializeObject<Models.MpStatusData>(json);
            if (data == null)
                throw new System.InvalidOperationException("Server returned invalid status data.");
            data.useGamelift = true;
            data.useLocalServer = false;
            return data;
        }

        [AffinityPatch(typeof(NetworkConfigSO), nameof(NetworkConfigSO.useLocalServer), AffinityMethodType.Getter)]
        private void SelectService(ref bool __result)
        {
            if (IsOverridingApi) __result = false;
        }

        [AffinityPrefix]
        [AffinityPatch(typeof(IgnoranceClient), "Start")]
        private void SelectTransport(IgnoranceClient __instance)
        {
            if (!IsOverridingApi || !DisableSsl) return;
            __instance.UseSsl = false;
            _logger.Info("Custom multiplayer server selected plain ENet");
        }

        // The 1.47 identity includes new game-specific data. Older BeatTogether
        // hosts can miss the initial flags. Publish the actual lobby state via
        // the game's normal standalone update once the lobby is active.
        [AffinityPostfix]
        [AffinityPatch(typeof(GameServerLobbyFlowCoordinator), nameof(GameServerLobbyFlowCoordinator.GetInitialGameState))]
        private void PublishLobbyState(GameServerLobbyFlowCoordinator __instance)
        {
            if (!IsOverridingApi) return;
            var manager = __instance._unifiedNetworkPlayerModel.connectedPlayerManager;
            if (manager == null || !manager.isConnected ||
                !(manager.localPlayer is BeatSaberConnectedPlayer local) || !local.HasState("in_menu"))
                return;
            manager.SendImmediately(local.GetPlayerStatePacket(), false);
            _logger.Debug("Sent current player state on entering the lobby");
        }

        [AffinityPatch(typeof(NetworkConfigSO), nameof(NetworkConfigSO.maxPartySize), AffinityMethodType.Getter)]
        private void GetMaxPartySize(ref int __result)
        {
            if (MaxPartySize.HasValue) __result = MaxPartySize.Value;
        }

        [AffinityPatch(typeof(NetworkConfigSO), nameof(NetworkConfigSO.quickPlaySetupUrl), AffinityMethodType.Getter)]
        private void GetQuickPlaySetupUrl(ref string __result)
        {
            if (QuickPlaySetupUrl == null)
                return;

            __result = QuickPlaySetupUrl;
        }

        [AffinityPatch(typeof(NetworkConfigSO), nameof(NetworkConfigSO.discoveryPort), AffinityMethodType.Getter)]
        private void GetDiscoveryPort(ref int __result)
        {
            if (DiscoveryPort == null)
                return;

            __result = DiscoveryPort.Value;
        }

        [AffinityPatch(typeof(NetworkConfigSO), nameof(NetworkConfigSO.partyPort), AffinityMethodType.Getter)]
        private void GetPartyPort(ref int __result)
        {
            if (PartyPort == null)
                return;

            __result = PartyPort.Value;
        }

        [AffinityPatch(typeof(NetworkConfigSO), nameof(NetworkConfigSO.multiplayerPort), AffinityMethodType.Getter)]
        private void GetMultiplayerPort(ref int __result)
        {
            if (MultiplayerPort == null)
                return;

            __result = MultiplayerPort.Value;
        }

    }
}
