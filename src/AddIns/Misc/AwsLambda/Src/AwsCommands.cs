using System;
using System.Text.RegularExpressions;

namespace ICSharpCode.AwsLambda
{
	/// <summary>
	/// The aws and dotnet lambda command lines this add-in uses, in one place. Reads ask for JSON and never print or store a
	/// credential: no command here reads a profile file, a secret key or a session token. The shapes follow AWS's documentation
	/// and have not been run against a real aws (docs/design.md, section 8).
	/// </summary>
	public static class AwsCommands
	{
		static readonly Regex SafeCharacters = new(@"^[A-Za-z0-9._:=/,@+-]+\z", RegexOptions.CultureInvariant);
		// Lambda function names: letters, digits, hyphens and underscores, 1 to 64 characters.
		static readonly Regex FunctionNamePattern = new(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant);
		static readonly Regex RegionPattern = new(@"^[a-z]{2}(-[a-z]+)+-[0-9]+\z", RegexOptions.CultureInvariant);
		// IAM role names: letters, digits and + = , . @ _ - up to 64 characters (a name, not an ARN).
		static readonly Regex RoleNamePattern = new(@"^[A-Za-z0-9+=,.@_-]{1,64}\z", RegexOptions.CultureInvariant);

		public const string FunctionNameRegex = "[A-Za-z0-9_-]{1,64}";
		public const string RegionRegex = "[a-z]{2}(-[a-z]+)+-[0-9]+";
		public const string RoleNameRegex = "[A-Za-z0-9+=,._@-]{1,64}";

		public static bool IsSafeValue(string value) => SafeCharacters.IsMatch(value);
		public static bool IsSafeOperand(string value) => IsSafeValue(value) && value[0] != '-';
		public static bool IsValidFunctionName(string value) => FunctionNamePattern.IsMatch(value);
		public static bool IsValidRegion(string value) => RegionPattern.IsMatch(value);
		public static bool IsValidRoleName(string value) => RoleNamePattern.IsMatch(value) && IsSafeOperand(value);

		public static string[] Version() => new[] { "--version" };
		public static string[] Identity() => new[] { "sts", "get-caller-identity", "--output", "json" };
		public static string[] Region() => new[] { "configure", "get", "region" };

		public static string[] ListFunctions(string region) =>
			new[] { "lambda", "list-functions", "--region", Operand(region, "region"), "--output", "json" };

		/// <summary>The latest hour of a function's log group, as plain text.</summary>
		public static string[] ReadLogs(string region, string function) =>
			new[] { "logs", "tail", "/aws/lambda/" + Operand(function, "function"), "--region", Operand(region, "region"), "--since", "1h", "--format", "short" };

		public static string[] SignIn() => new[] { "sso", "login" };

		/// <summary>Run in the integrated terminal (the tool is <c>dotnet lambda</c>, from Amazon.Lambda.Tools).</summary>
		public static string[] Deploy(string function, string region, string roleName)
		{
			if (!IsValidFunctionName(function) || !IsSafeOperand(function))
				throw new AwsException($"'{function}' is not a valid Lambda function name: letters, digits, hyphens and underscores, at most 64 characters.");
			if (!IsValidRegion(region))
				throw new AwsException($"'{region}' does not look like an AWS region such as us-east-1.");
			if (!IsValidRoleName(roleName))
				throw new AwsException($"'{roleName}' is not a valid IAM role name (give the name, not the ARN).");
			return new[] { "lambda", "deploy-function", function, "--region", region, "--function-role", roleName };
		}

		static string Operand(string value, string what)
		{
			if (string.IsNullOrEmpty(value) || !IsSafeOperand(value))
				throw new AwsException($"The {what} '{value}' contains characters that are not allowed.");
			return value;
		}
	}
}
