using BGNet.Core.GameLift;
using MultiplayerCore.Networking;
using MultiplayerCore.Patchers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OculusStudios.MetaNetworking.Utils;
using OculusStudios.Platform.Core;
using Steamworks;
using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace MultiplayerCore.Objects
{
    // PC 1.47 uses a different authentication flow on official servers.
    // Keep that provider intact and adapt only the custom matchmaking request.
    public sealed class CustomPlayerSessionProvider : GameLiftPlayerSessionProvider, IGameLiftPlayerSessionProvider
    {
        internal NetworkConfigPatcher? Server;
        private readonly INetworkConfig config;
        private static readonly HttpClient Client = new(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false
        }) { MaxResponseContentBufferSize = 262144, Timeout = TimeSpan.FromSeconds(35) };

        public CustomPlayerSessionProvider(INetworkConfig networkConfig, IMultiplayerStatusModel statusModel,
            IMetaApiUserAgentProvider agent) : base(networkConfig, statusModel, agent) => config = networkConfig;

        private static async Task<GetMultiplayerInstanceResponse> Post(string url, JObject body, CancellationToken ct)
        {
            using var content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
            using var response = await Client.PostAsync(url, content, ct);
            if (!response.IsSuccessStatusCode)
            {
                Plugin.Logger.Warn($"BeatTogether returned HTTP {(int)response.StatusCode}");
                throw new ConnectionFailedException(ConnectionFailedReason.MultiplayerApiUnreachable);
            }
            var json = await response.Content.ReadAsStringAsync();
            return JsonConvert.DeserializeObject<GetMultiplayerInstanceResponse>(json);
        }

        public new async Task<PlayerSessionInfo> GetGameLiftPlayerSessionInfo(
            IAuthenticationTokenProvider authenticationTokenProvider, string userId,
            BeatmapLevelSelectionMask beatmapLevelSelectionMask, GameplayServerConfiguration gameplayServerConfiguration,
            string secret, string code, CancellationToken cancellationToken)
        {
            var url = Server?.GraphUrl?.TrimEnd('/');
            if (url == null)
                return await base.GetGameLiftPlayerSessionInfo(authenticationTokenProvider, userId,
                    beatmapLevelSelectionMask, gameplayServerConfiguration, secret, code, cancellationToken);
            var platform = authenticationTokenProvider.GetTokenPlatform(PlatformEnvironment.Production);
            if (platform != AuthenticationToken.PlatformType.Steam)
                throw new ConnectionFailedException(ConnectionFailedReason.AuthenticationFailed);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var token = timeout.Token;
            string? ticketId = null, placementId = null;
            string proof = string.Empty;
            string steamId = SteamUser.GetSteamID().ToString();
            JObject Request() => LegacyMatchmakingRequest.AddCredentials(JObject.FromObject(
                new GetMultiplayerInstanceRequest(Application.version, config.serviceEnvironment, userId,
                    beatmapLevelSelectionMask, gameplayServerConfiguration, platform, secret, code,
                    GetAverageLatencies(), ticketId, placementId, config.customLocation)), steamId, proof);

            // The legacy BeatTogether service does not specify a Web API identity.
            // Never reuse the ticket obtained by the game for its cross-platform backend.
            var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handle = HAuthTicket.Invalid;
            using var callback = Callback<GetTicketForWebApiResponse_t>.Create(result =>
            {
                if (!result.m_hAuthTicket.Equals(handle)) return;
                if (result.m_eResult == EResult.k_EResultOK && result.m_cubTicket > 0 &&
                    result.m_cubTicket <= result.m_rgubTicket.Length)
                    ready.TrySetResult(BitConverter.ToString(result.m_rgubTicket, 0, result.m_cubTicket).Replace("-", ""));
                else ready.TrySetException(new ConnectionFailedException(ConnectionFailedReason.AuthenticationFailed));
            });
            try
            {
                token.ThrowIfCancellationRequested();
                handle = SteamUser.GetAuthTicketForWebApi(null);
                if (handle.Equals(HAuthTicket.Invalid))
                    throw new ConnectionFailedException(ConnectionFailedReason.AuthenticationFailed);
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    wait.CancelAfter(TimeSpan.FromSeconds(12));
                    using var registration = wait.Token.Register(() => ready.TrySetCanceled());
                    proof = await ready.Task;
                }
                Plugin.Logger.Info($"Requesting BeatTogether session for {Application.version}");
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var response = await Post(url + "/beat_saber_get_multiplayer_instance", Request(), token);
                    if (response.errorCode != MultiplayerPlacementErrorCode.Success &&
                        response.errorCode != MultiplayerPlacementErrorCode.RequestTimeout)
                    {
                        Plugin.Logger.Warn($"BeatTogether matchmaking error {(int)response.errorCode}");
                        throw new ConnectionFailedException(response.errorCode.ToConnectionFailedReason());
                    }
                    if (response.playerSessionInfo != null && !string.IsNullOrEmpty(response.playerSessionInfo.gameSessionId)
                        && !string.IsNullOrEmpty(response.playerSessionInfo.playerSessionId))
                    {
                        Plugin.Logger.Info("BeatTogether session assigned");
                        return response.playerSessionInfo;
                    }
                    ticketId = response.ticketId;
                    placementId = response.placementId;
                    if (string.IsNullOrEmpty(ticketId) && string.IsNullOrEmpty(placementId))
                        throw new ConnectionFailedException(ConnectionFailedReason.Timeout);
                    await Task.Delay(Math.Max(100, response.pollIntervalMs), token);
                }
            }
            catch (OperationCanceledException)
            {
                if (!string.IsNullOrEmpty(ticketId) || !string.IsNullOrEmpty(placementId))
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    try { await Post(url + "/beat_saber_multiplayer_cancel_matchmaking_ticket", Request(), cleanup.Token); }
                    catch (Exception) { Plugin.Logger.Warn("Matchmaking cancellation did not complete"); }
                }
                cancellationToken.ThrowIfCancellationRequested();
                throw new ConnectionFailedException(ConnectionFailedReason.Timeout);
            }
            catch (Exception e) when (e is HttpRequestException || e is JsonException)
            {
                Plugin.Logger.Warn($"BeatTogether request failed ({e.GetType().Name})");
                throw new ConnectionFailedException(ConnectionFailedReason.MultiplayerApiUnreachable);
            }
            finally
            {
                if (!handle.Equals(HAuthTicket.Invalid)) SteamUser.CancelAuthTicket(handle);
            }
        }
    }
}
