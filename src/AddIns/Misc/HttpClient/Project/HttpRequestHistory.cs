using System;
using System.IO;
using System.Net.Http;
using System.Text;
using ICSharpCode.SharpDevelop;
using ICSharpCode.Core;

namespace OpenDevelop.HttpClient
{
    /// <summary>
    /// Manages HTTP request history.
    /// </summary>
    public static class HttpRequestHistory
    {
        // Beside the IDE's other settings, so each configuration directory keeps its own history.
        private static string HistoryDir => Path.Combine(SD.PropertyService.ConfigDirectory, "HttpClient");

        private static string HistoryFile => Path.Combine(HistoryDir, "history.txt");

        public static void Record(string method, string url, int statusCode, string? requestName)
        {
            try
            {
                Directory.CreateDirectory(HistoryDir);
                var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {method} {url} -> {statusCode}" +
                            (string.IsNullOrEmpty(requestName) ? "" : $" ({requestName})") + "\n";
                File.AppendAllText(HistoryFile, entry);
            }
            catch { }
        }

        public static string GetHistory()
        {
            try
            {
                if (File.Exists(HistoryFile))
                    return File.ReadAllText(HistoryFile);
            }
            catch { }
            return "";
        }

        public static void Clear()
        {
            try
            {
                if (File.Exists(HistoryFile))
                    File.Delete(HistoryFile);
            }
            catch { }
        }
    }
}
