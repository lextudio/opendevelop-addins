using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.HttpClient
{
    [Contribution]
    public sealed class OidcAuthCodeLoginCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("OIDC Browser Login") {
            ItemId = "OidcAuthCodeLogin",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            Order = 12,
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
                var token = await OidcAuthorizationCode.LoginAsync(authority, clientId, scope);
                if (token is not null)
                {
                    Environment.SetEnvironmentVariable("OIDC_ACCESS_TOKEN", token);
                    SD.MessageService.ShowMessage("OIDC login successful. Token stored in OIDC_ACCESS_TOKEN.");
                }
                else
                {
                    SD.MessageService.ShowMessage("OIDC login failed.");
                }
            }
            catch (Exception ex)
            {
                SD.MessageService.ShowMessage("OIDC error: " + ex.Message);
            }
        }
    }
}
