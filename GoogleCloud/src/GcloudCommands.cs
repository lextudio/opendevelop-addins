using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ICSharpCode.GoogleCloud
{
	/// <summary>
	/// The gcloud command lines this add-in uses, in one place. Reads ask for <c>--format=json</c> and <c>--quiet</c> (gcloud's
	/// default output may change; prompts must not block a background call). No command here prints or stores a credential.
	/// </summary>
	public static class GcloudCommands
	{
		static readonly Regex SafeCharacters = new(@"^[A-Za-z0-9._:=/,@-]+$", RegexOptions.CultureInvariant);
		static readonly Regex ServiceNamePattern = new("^[a-z]([-a-z0-9]{0,47}[a-z0-9])?$", RegexOptions.CultureInvariant);
		static readonly Regex RegionPattern = new("^[a-z]+-[a-z]+[0-9]+$", RegexOptions.CultureInvariant);

		/// <summary>The text of <see cref="ServiceNamePattern"/> for an input prompt (the whole text must match).</summary>
		public const string ServiceNameRegex = "[a-z]([-a-z0-9]{0,47}[a-z0-9])?";

		/// <summary>Only characters that no shell treats specially. Applied to every argument that goes through cmd.exe.</summary>
		public static bool IsSafeValue(string value) => SafeCharacters.IsMatch(value);

		/// <summary>A value typed by the user (project, region, service): safe characters, and never read as a flag.</summary>
		public static bool IsSafeOperand(string value) => IsSafeValue(value) && value[0] != '-';

		// Cloud Run service names: lowercase letters, digits and hyphens, starting with a letter, at most 49 characters.
		// The limit is from memory of the service rules, not from a page read for this design (docs/design.md, section 8).
		public static bool IsValidServiceName(string value) => ServiceNamePattern.IsMatch(value);

		public static bool IsValidRegion(string value) => RegionPattern.IsMatch(value);

		public static string[] Version() => new[] { "--version" };

		public static string[] ConfigList() => new[] { "config", "list", "--format=json", "--quiet" };

		public static string[] AuthList() => new[] { "auth", "list", "--format=json", "--quiet" };

		public static string[] ListServices(string project) =>
			new[] { "run", "services", "list", "--project", Operand(project, "project"), "--format=json", "--quiet" };

		public static string[] ReadLogs(string project, string region, string service, int limit) =>
			new[] { "run", "services", "logs", "read", Operand(service, "service"), "--project", Operand(project, "project"),
				"--region", Operand(region, "region"), "--limit", Math.Clamp(limit, 1, 500).ToString(System.Globalization.CultureInfo.InvariantCulture), "--quiet" };

		/// <summary>Run in the integrated terminal, so the user answers gcloud's questions (such as allowing unauthenticated access) there.</summary>
		public static string[] Deploy(string project, string region, string service) =>
			new[] { "run", "deploy", Operand(service, "service"), "--source", ".", "--project", Operand(project, "project"), "--region", Operand(region, "region") };

		public static string[] SignIn() => new[] { "auth", "login" };

		public static string[] SignInApplicationDefault() => new[] { "auth", "application-default", "login" };

		static string Operand(string value, string what)
		{
			if (string.IsNullOrEmpty(value) || !IsSafeOperand(value))
				throw new GcloudException($"The {what} '{value}' contains characters that are not allowed.");
			return value;
		}
	}
}
