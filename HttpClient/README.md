# OpenDevelop HTTP Client Add-in

An OpenDevelop add-in that provides HTTP client support for `.http` and `.rest` files, similar to VS Code's REST Client extension.

## Features

- Open and edit `.http` / `.rest` files in OpenDevelop
- Syntax highlighting for HTTP requests
- Send HTTP requests and view responses
- Variable support (file variables, environment variables, system variables)
- Named requests for request chaining
- Request separator (`###`) support
- Authentication (Basic, Bearer, Digest, AWS Signature v4, Cognito, OAuth2, Azure AD v2, OIDC, SSL client cert)
- Cookie jar for subsequent requests
- Proxy support
- cURL import/export
- Code snippet generation (Python, JavaScript, C#, cURL)
- Request history
- Hover tooltips and Go to Definition
- Code completion (Ctrl+Space)

## Installation

Download `HttpClient.odaddin` from a [release](https://github.com/lextudio/opendevelop-addins/releases), or build it
from the repository root with `./pack.sh HttpClient` (it lands in `artifacts/odaddin/HttpClient.odaddin`). Install it with
**Tools > AddIn Manager > Install from file** and restart OpenDevelop. It needs OpenDevelop 6.0.0 or later, which ships
`OpenDevelop.Extensibility`.

## Usage

1. Create a `.http` or `.rest` file in your project
2. Write HTTP requests:

```http
GET https://httpbin.org/get HTTP/1.1
Accept: application/json

###

POST https://httpbin.org/post HTTP/1.1
Content-Type: application/json

{
  "name": "test",
  "value": 42
}
```

3. Place cursor on a request and press **Tools > HTTP Client > Send HTTP Request** (or right-click > Send HTTP Request)
4. View the response in a new document tab

### Variables

```http
@host = api.example.com
@token = {{$guid}}

GET https://{{host}}/api/users HTTP/1.1
Authorization: Bearer {{token}}
```

### Environments

Create `http-client.env.json` beside the `.http` file:

```json
{
  "dev": {
    "host": "localhost:8080",
    "token": "dev-token"
  },
  "prod": {
    "host": "api.example.com",
    "token": "prod-token"
  }
}
```

Switch environments via **Tools > HTTP Client > Switch HTTP Environment**.

### Authentication

```http
# Basic Auth
GET https://httpbin.org/basic-auth/user/pass HTTP/1.1
Authorization: Basic user pass

# Bearer Token
GET https://api.example.com/data HTTP/1.1
Authorization: Bearer {{token}}

# AWS Signature v4
GET https://s3.amazonaws.com/bucket/key HTTP/1.1
Authorization: AWS accessKey secretKey region:us-east-1 service:s3
```

## Architecture

This add-in leverages [Microsoft.DotNet.Interactive.Http.Parsing](https://github.com/dotnet/interactive/tree/main/src/Microsoft.DotNet.Interactive.Http.Parsing) (MIT licensed) for parsing `.http` files and converting parsed requests to .NET `HttpRequestMessage` objects. The parser source is embedded in the `src/Parsing/` directory.

## Building and testing

From the repository root:

```bash
./build.sh HttpClient/src/OpenDevelop.HttpClient.csproj
./build.sh HttpClient/tests/HttpClient.Tests.csproj   # then run the built executable
```

The IDE journeys are `HttpClientTests` in `tests/IntegrationTests`.

## License

MIT (same as Microsoft.DotNet.Interactive.Http.Parsing)