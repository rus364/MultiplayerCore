using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using JetBrains.Annotations;
using SiraUtil.Logging;

namespace MultiplayerCore.Objects
{
    public class MpLevelLoader : MultiplayerLevelLoader, IProgress<double>
    {
        public event Action<double> progressUpdated = null!;

        public ILevelGameplaySetupData? CurrentLoadingData => _gameplaySetupData;

        internal readonly IBeatSaberMultiplayerSessionManager _sessionManager;
		internal readonly MpLevelDownloader _levelDownloader;
		internal readonly MpEntitlementChecker _entitlementChecker;
		internal readonly IMenuRpcManager _rpcManager;
		internal readonly SiraLog _logger;

        private readonly Patchers.NetworkConfigPatcher _network;
        private bool _serverStarted;
        private long? _firstStateRequest;
        private long _nextStateRequest;

        internal MpLevelLoader(
            IBeatSaberMultiplayerSessionManager sessionManager,
            MpLevelDownloader levelDownloader,
            NetworkPlayerEntitlementChecker entitlementChecker,
            IMenuRpcManager rpcManager,
            Patchers.NetworkConfigPatcher network,
            SiraLog logger)
        {
            _sessionManager = sessionManager;
            _levelDownloader = levelDownloader;
            _entitlementChecker = (entitlementChecker as MpEntitlementChecker)!;
            _rpcManager = rpcManager;
            _logger = logger;
            _network = network;
        }

        [UsedImplicitly]
        public void LoadLevel_override(string levelId)
        {
            _serverStarted = false;
            _firstStateRequest = null;
            _nextStateRequest = 0;
            var levelHash = Utilities.HashForLevelID(levelId);
            
            if (levelHash == null)
            {
                _logger.Debug($"Ignoring level (not a custom level hash): {levelId}");
                return;
            }
            
            var downloadNeeded = !SongCore.Collections.songWithHashPresent(levelHash);
            
            _logger.Debug($"Loading level: {levelId} (downloadNeeded={downloadNeeded})");
            
            if (downloadNeeded)
                _getBeatmapLevelResultTask = DownloadBeatmapLevelAsync(levelId, _getBeatmapCancellationTokenSource.Token);
        }

        // The host may still be in Lobby when the local countdown expires.
        // Starting the scene then causes the game to exit on its first state reply.
        internal bool HostStarted()
        {
            if (!_network.IsOverridingApi || !_sessionManager.isConnected || _serverStarted) return true;
            long now = Environment.TickCount & int.MaxValue;
            if (!_firstStateRequest.HasValue || now < _firstStateRequest.Value)
            {
                _firstStateRequest = now;
                _nextStateRequest = now;
            }
            if (now - _firstStateRequest.Value >= 6000)
            {
                _logger.Warn("No game state confirmation in 6 s, returning to normal scene checks");
                return true;
            }
            if (now >= _nextStateRequest)
            {
                _nextStateRequest = now + 500;
                _rpcManager.GetMultiplayerGameState();
            }
            return false;
        }

        internal void OnHostState(string sender, MultiplayerGameState state)
        {
            if (!_firstStateRequest.HasValue || _serverStarted || state != MultiplayerGameState.Game ||
                _loaderState != MultiplayerBeatmapLoaderState.WaitingForCountdown ||
                _sessionManager.connectionOwner?.userId != sender) return;
            _serverStarted = true;
            _logger.Info("Host confirmed gameplay, transitioning to the level");
        }

        internal void ReportLoadedChart()
        {
            var key = _gameplaySetupData.beatmapKey;
            var required = _beatmapLevelData == null ? null :
                SongCore.Collections.GetCustomLevelSongDifficultyData(key)?.additionalDifficultyData?._requirements;
            ReportLoadStatus(_rpcManager, key, ref _beatmapLevelData, required, SongCore.Collections.capabilities);
            if (_beatmapLevelData == null)
                _logger.Warn($"Cannot play {key.levelId} ({key.characteristic.ToString().Replace("Degree360","360Degree").Replace("Degree90","90Degree")}, {key.difficulty})");
        }

        private static void ReportLoadStatus(IMenuRpcManager rpc, BeatmapKey key, ref IBeatmapLevelData? data,
            string[]? required, IEnumerable<string> capabilities)
        {
            // WaitingForCountdown is reached on both success and failure.
            bool playable = data != null && data.ContainsBeatmapData(in key) &&
                (required == null || required.All(r => string.IsNullOrEmpty(r) || capabilities.Contains(r)));
            if (!playable)
                data = null;
            rpc.SetIsEntitledToLevel(key.levelId, playable ? EntitlementsStatus.Ok : EntitlementsStatus.NotOwned);
        }

        public void Report(double value)
            => progressUpdated?.Invoke(value); 

        /// <summary>
        /// Downloads a custom level, and then loads and returns its data.
        /// </summary>
        private async Task<LoadBeatmapLevelDataResult> DownloadBeatmapLevelAsync(string levelId, CancellationToken cancellationToken)
        {
            // Download from BeatSaver
            var success = await _levelDownloader.TryDownloadLevel(levelId, cancellationToken, this);
            if (!success)
                return LoadBeatmapLevelDataResult.BeatmapLevelDataNotFound;

            // Reload custom level set
            _logger.Debug("Reloading custom level collection...");
            while (!SongCore.Loader.AreSongsLoaded)
            {
                await Task.Delay(25, cancellationToken);
			}
            
			// Load level data
			var method = AccessTools.Method(_beatmapLevelsModel.GetType(), nameof(_beatmapLevelsModel.LoadBeatmapLevelDataAsync));
			LoadBeatmapLevelDataResult loadResult = LoadBeatmapLevelDataResult.BeatmapLevelDataNotFound;
			if (method != null)
			{
				if (method.GetParameters().Length > 2)
					loadResult = await (Task<LoadBeatmapLevelDataResult>)method.Invoke(_beatmapLevelsModel,
						new object[] { levelId, 0, cancellationToken });
                else if (method.GetParameters().Length == 2)
	                loadResult = await (Task<LoadBeatmapLevelDataResult>)method.Invoke(_beatmapLevelsModel,
		                new object[] { levelId, cancellationToken });
                else throw new NotSupportedException("Game version not supported");
			}
            //var loadResult = await _beatmapLevelsModel.LoadBeatmapLevelDataAsync(levelId, BeatmapLevelDataVersion.Original, cancellationToken);
            if (loadResult.isError) 
				_logger.Error($"Custom level data could not be loaded after download: {levelId}");
			return loadResult;
		}
    }
}
