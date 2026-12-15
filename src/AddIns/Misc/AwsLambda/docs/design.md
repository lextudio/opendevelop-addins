# AWS Lambda add-in: research and design

Status: design and Phase 1 (2026-12-15). Written after the Google Cloud and Azure Functions add-ins; it follows their pattern on purpose.
Items marked **[unverified]** come from web pages read for this design (listed in section 9), not from running the tools:
`aws`, `sam` and `dotnet lambda` are not installed on the development machine.

## 1. Summary and recommendation

AWS has no single "local functions host" like Azure's `func`. For .NET the practical target is **AWS Lambda**, and AWS ships a .NET-specific
tool chain: project templates (`Amazon.Lambda.Templates`), the `dotnet lambda` global tool (`Amazon.Lambda.Tools`), and a local emulator of
the Lambda Runtime API (`Amazon.Lambda.TestTool`). The recommendation is a small add-in that wraps those tools and the `aws` CLI, exactly
like the Google Cloud add-in wraps `gcloud`:

- Show the state of `aws` (version, caller identity, region) and list the account's Lambda functions and their logs.
- Deploy the active project with `dotnet lambda deploy-function` in the integrated terminal, after a confirmation that names the account and region.
- Never handle a credential: signing in is `aws sso login` (or the user's own profile) in the terminal.
- Local run and debug is Phase 2 (section 6).

## 2. What exists **[unverified]**

- Lambda has a managed **.NET 10** runtime (`dotnet10`, Amazon Linux 2023, deprecation 2028-11-14) and .NET 8; Native AOT is the default for file-based apps.
- `dotnet tool install -g Amazon.Lambda.Tools` gives `dotnet lambda deploy-function <name> --function-role <role-name> [--function-runtime dotnet10]`
  (a project folder; version 6.0.0 or later for file-based apps). If the function exists it updates the code.
- `dotnet new install Amazon.Lambda.Templates` gives `lambda.EmptyFunction` and others.
- `dotnet tool install -g Amazon.Lambda.TestTool` gives `dotnet lambda-test-tool start` (Lambda emulator on 5050, API Gateway emulator on 5051);
  it implements the Lambda Runtime API, so the function runs as an ordinary process: F5 and breakpoints need nothing special.
- `aws sts get-caller-identity`, `aws configure get region`, `aws lambda list-functions --region R --output json`, `aws logs tail /aws/lambda/<name>`.
  Credentials and region come from the user's profile or SSO (`aws sso login`), kept by the CLI.

## 3. Local emulation

LocalStack was the usual choice. Since March 2026 it is one image that needs an account and an auth token (free for individuals and
qualifying open source, paid from about 39 USD a month; sources disagree on which tier includes Lambda). It cannot be a default
dependency of an open add-in or of automated tests. The Lambda Test Tool needs no account and covers the Lambda path. **Decision:** no LocalStack
preset in Phase 1; revisit only if a free, redistributable emulator appears. Container Manager presets stay available for users who run one.

## 4. Scope

Phase 1 (this commit): window (status, functions, details), Refresh, Sign In (`aws sso login`), Logs, Copy ARN, Help; Tools > Options page for
the `aws` location; **Deploy to Lambda...** (Tools and project context menu): validates, asks for function name, region and the IAM role *name*,
confirms, runs `dotnet lambda deploy-function` in the terminal. Unit tests, an integration journey with a fake `aws`, manual page, README row.

Not in Phase 1: creating a role, API Gateway, SAM, containers, CDK, CI/CD, multi-account switching.

## 5. Safety

- Credentials: none read, shown or stored. No `aws configure get aws_secret_access_key`, no `sts get-session-token`, no profile files read.
- Deploy is outward-facing and may cost money: workspace trust required, a confirmation shows account id, region, function and role, and the command line.
- Every user-typed operand is validated (no leading `-`, no shell metacharacters; the Windows launcher is a `.cmd`, so arguments pass through cmd.exe).
- The add-in never creates IAM roles or policies; the role must exist.

## 6. Phase 2 (not built)

- **New Lambda project**: `dotnet new lambda.EmptyFunction`, after checking that the template pack is installed.
- **Run locally**: start `dotnet lambda-test-tool start` and the project (needs the process runner decided in the Azure design, section 12).
- **Debug**: F5 on the project with the Test Tool running; `AttachDebuggerAsync` is available if the function must be started by the tool.
- **Tool installation hints** for `Amazon.Lambda.Tools` (a missing tool shows the install command; the add-in does not install tools by itself).

## 7. Testing

Unit tests: command construction and validation, JSON parsing of the documented shapes, locator, deploy planner. Integration: a fake `aws`
script (like the Google Cloud journey) driving the window, the Options override and the deploy confirmation up to the exact terminal command.
A real deploy needs an AWS account and role and creates a billable resource: manual check only; the manual page says so.

## 8. Risks

- Everything about real `aws` output is **[unverified]** until captured on a machine with `aws` installed.
- `dotnet lambda` options change between versions: the add-in passes only `--function-role` and the function name (plus the project folder as working directory).
- AWS may change the runtime list; the deploy planner warns, it does not block.

## 9. Sources read (2026-12-15)

AWS Compute Blog ".NET 10 runtime now available in AWS Lambda"; AWS Lambda developer guide "Building Lambda functions with C#" and
"Deploy .NET Lambda functions with container images"; NuGet pages of Amazon.Lambda.TestTool; LocalStack's "Road ahead" and pricing posts
and the InfoQ report (2026-02). Not read: the `aws` CLI reference pages, the Amazon.Lambda.Tools changelog.
