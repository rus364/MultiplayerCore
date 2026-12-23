using SiraUtil.Affinity;

namespace MultiplayerCore.Patchers
{
    internal class ModeSelectionPatcher : IAffinity
    {
        private string _lastQuickUrl = string.Empty;
        private string _lastStatusUrl = string.Empty;

        private readonly MultiplayerCore.Patchers.NetworkConfigPatcher _server;
        private readonly INetworkConfig _networkConfig;

        internal ModeSelectionPatcher(
            MultiplayerCore.Patchers.NetworkConfigPatcher server, INetworkConfig networkConfig)
        {
            _networkConfig = networkConfig;
            _server = server;
        }

        [AffinityPrefix]
        [AffinityPatch(typeof(MultiplayerStatusModel), nameof(MultiplayerStatusModel.IsAvailabilityTaskValid))]
        private bool IsAvailabilityTaskValid(ref bool __result)
        {
            if ((_server.MasterServerStatusUrl ?? _networkConfig.graphApiBaseUrl) == _lastStatusUrl)
                return true;
            _lastStatusUrl = (_server.MasterServerStatusUrl ?? _networkConfig.graphApiBaseUrl);
            __result = false;
            return false;
        }

        [AffinityPrefix]
        [AffinityPatch(typeof(QuickPlaySetupModel), nameof(QuickPlaySetupModel.IsQuickPlaySetupTaskValid))]
        private bool IsQuickplaySetupTaskValid(ref bool __result)
        {
            if ((_server.QuickPlaySetupUrl ?? _networkConfig.graphApiBaseUrl) == _lastQuickUrl)
                return true;
            _lastQuickUrl = (_server.QuickPlaySetupUrl ?? _networkConfig.graphApiBaseUrl);
            __result = false;
            return false;
        }

        // If there is no availability data, assume that it's fine
        [AffinityPrefix]
        [AffinityPatch(typeof(MultiplayerUnavailableReasonMethods), nameof(MultiplayerUnavailableReasonMethods.TryGetMultiplayerUnavailableReason))]
        private bool GetMultiplayerUnavailableReason(MultiplayerStatusData? data, ref bool __result)
        {
            if (data != null)
                return true;
            __result = false;
            return false;
        }
    }
}
