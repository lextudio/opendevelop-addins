using System.Text.Json;

namespace ICSharpCode.GtkDesigner;

/// <summary>The texts that the design host sends to the IDE, in the language of the IDE. The host has no resource service, so it
/// reads the string resources of the add-in, which are in the folder above its own. Without them the texts are English.</summary>
static class GtkText
{
	public const string LanguageVariable = "OPENDEVELOP_UI_LANGUAGE";

	static readonly Lazy<Dictionary<string, string>> texts = new(() => Load(
		Path.Combine(AppContext.BaseDirectory, "..", ".vsextension"), Environment.GetEnvironmentVariable(LanguageVariable)));

	public static string Get(string key, string english) => texts.Value.GetValueOrDefault("GtkDesigner." + key) ?? english;

	/// <summary>A menu path in the user's language. A word without a translation here stays in English: the IDE translates the words
	/// that all designers have, and the names of controls have none.</summary>
	public static string Menu(string path) => string.Join('/', path.Split('/').Select(word => Get(MenuKey(word), word)));

	public static string MenuKey(string word)
		=> "Menu." + string.Concat(word.Replace("+1", "Plus").Replace("-1", "Minus").Where(char.IsAsciiLetter));

	/// <summary>The translated texts of a language; those of pt-br go before those of pt.</summary>
	public static Dictionary<string, string> Load(string folder, string? language)
	{
		var result = new Dictionary<string, string>(StringComparer.Ordinal);
		for (var code = language; !string.IsNullOrEmpty(code); code = code.LastIndexOf('-') is > 0 and var dash ? code[..dash] : null) {
			try {
				var file = Path.Combine(folder, code, "string-resources.json");
				if (!File.Exists(file)) continue;
				using var document = JsonDocument.Parse(File.ReadAllBytes(file));
				foreach (var text in document.RootElement.EnumerateObject())
					if (text.Value.GetString() is { Length: > 0 } value) result.TryAdd(text.Name, value);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
				Console.Error.WriteLine("GtkDesigner.Host: the texts of '" + code + "' could not be read: " + ex.Message);
			}
		}
		return result;
	}
}
