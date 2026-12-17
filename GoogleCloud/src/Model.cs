using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.CloudTools;

namespace ICSharpCode.GoogleCloud
{
	/// <summary>A gcloud call failed or printed something this add-in cannot read. The message is shown to the user.</summary>
	public sealed class GcloudException : CliException
	{
		public GcloudException(string message) : base(message) { }
	}

	/// <summary>The part of <c>gcloud config list</c> this add-in shows.</summary>
	public sealed record GcloudConfig(string? Account, string? Project, string? Region);

	public sealed record GcloudAccount(string Account, bool Active);

	/// <summary>One Cloud Run service of <c>gcloud run services list</c>.</summary>
	public sealed record CloudRunService(string Name, string Region, string? Url, bool? Ready, string? LatestRevision);

	/// <summary>
	/// Whether Application Default Credentials exist. Only the existence of the well-known file is tested; the file is never read,
	/// because it holds a refresh token.
	/// </summary>
	public sealed record AdcState(bool FilePresent, bool EnvironmentVariableSet, string FilePath);

	public sealed record GcloudStatus(
		bool Available, string? ExecutablePath, string? Version, string? Account, string? Project, string? Region, AdcState? Adc, string Detail)
	{
		public static GcloudStatus NotLoaded { get; } = new(false, null, null, null, null, null, null, "Not loaded yet.");
	}
}
