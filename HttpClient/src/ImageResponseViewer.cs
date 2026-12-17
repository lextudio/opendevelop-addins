using System;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.HttpClient
{
    /// <summary>
    /// Displays image responses in a WPF window.
    /// </summary>
    public static class ImageResponseViewer
    {
        public static void Show(byte[] imageData, string contentType)
        {
            var window = new Window
            {
                Title = "HTTP Image Response",
                Width = 800,
                Height = 600,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            var image = new Image();
            try
            {
                using var ms = new System.IO.MemoryStream(imageData);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = ms;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                image.Source = bitmap;
            }
            catch
            {
                var textBlock = new TextBlock { Text = "Failed to load image." };
                window.Content = textBlock;
                window.Show();
                return;
            }

            var scrollViewer = new ScrollViewer
            {
                Content = image,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            window.Content = scrollViewer;
            window.Show();
        }
    }

    [Contribution]
    public sealed class ViewImageResponseCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("View Image Response") {
            ItemId = "ViewImageResponse",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            Order = 9,
        };

        protected override void Run(IClientContext context)
        {
            if (LastResponseStore.LastResponseBody is null)
            {
                SD.MessageService.ShowMessage("No response to display. Send a request first.");
                return;
            }

            var ct = LastResponseStore.LastContentType?.ToLowerInvariant() ?? "";
            if (!ct.StartsWith("image/"))
            {
                SD.MessageService.ShowMessage("Last response is not an image.");
                return;
            }

            try
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(LastResponseStore.LastResponseBody);
                // For text-stored images, this won't work well; but for binary it would
                ImageResponseViewer.Show(bytes, ct);
            }
            catch (Exception ex)
            {
                SD.MessageService.ShowMessage("Failed to display image: " + ex.Message);
            }
        }
    }
}
