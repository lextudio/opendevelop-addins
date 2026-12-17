using System;
using System.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.HttpClient
{
    [Contribution]
    public sealed class OidcLoginCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("OIDC Device Code Login") {
            ItemId = "OidcLogin",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            Order = 11,
        };

        protected override void Run(IClientContext context)
        {
            var authority = Environment.GetEnvironmentVariable("OIDC_AUTHORITY") ?? "https://login.microsoftonline.com/common";
            var clientId = Environment.GetEnvironmentVariable("OIDC_CLIENT_ID") ?? "";
            var scope = Environment.GetEnvironmentVariable("OIDC_SCOPE") ?? "openid profile";

            if (string.IsNullOrEmpty(clientId))
            {
                SD.MessageService.ShowMessage("Set OIDC_CLIENT_ID environment variable first.");
                return;
            }

            LoginAsync(authority, clientId, scope);
        }

        static async void LoginAsync(string authority, string clientId, string scope)
        {
            try
            {
                var (deviceCode, userCode, verificationUri, interval) =
                    await OidcDeviceCode.RequestDeviceCodeAsync(authority, clientId, scope);

                if (string.IsNullOrEmpty(deviceCode) || string.IsNullOrEmpty(userCode))
                {
                    SD.MessageService.ShowMessage("Failed to request device code.");
                    return;
                }

                SD.MessageService.ShowMessage($"Go to {verificationUri} and enter code: {userCode}");

                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                var token = await OidcDeviceCode.PollForTokenAsync(authority, clientId, deviceCode!, interval, cts.Token);

                if (token is not null)
                {
                    Environment.SetEnvironmentVariable("OIDC_ACCESS_TOKEN", token);
                    SD.MessageService.ShowMessage("OIDC login successful. Token stored in OIDC_ACCESS_TOKEN.");
                }
                else
                {
                    SD.MessageService.ShowMessage("OIDC login failed or timed out.");
                }
            }
            catch (Exception ex)
            {
                SD.MessageService.ShowMessage("OIDC error: " + ex.Message);
            }
        }
    }
}
