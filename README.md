# Syncfusion AI SDK demos for Blazor

Sample apps that show the Syncfusion AI SDK in Blazor. There are two apps with the same six samples:

- `Blazor-Server-Demos/`: Blazor Server app.
- `Blazor-WASM-Demos/`: Blazor WebAssembly app with a host project. The AI SDK runs in the browser, and the host keeps your provider key and calls the model provider.

Samples:

- Complete AI Workflow
- Generation and Streaming
- Tools and Approval
- Models and Fallback
- Structured Output
- Diagnostics

## Upcoming public release

The Syncfusion AI SDK packages (`Syncfusion.AI.*`) come with the upcoming public release on NuGet. Until they are published, `dotnet restore` fails with a 404 for these packages. All `Syncfusion.*` packages use the latest public version (`*`).

## Prerequisites

- .NET SDK 8, 10 or 11. Pick the project that matches your SDK (files end in `_NET8`, `_NET10` or `_NET11`).
- An API key for an AI provider: Azure OpenAI, OpenAI, Anthropic, Google Gemini, AWS Bedrock, Mistral, or a local Ollama endpoint.
- Optional: a Syncfusion license key.

## Run the Blazor Server app

```bash
cd Blazor-Server-Demos
dotnet restore Blazor_Server_Demos_NET8.csproj
dotnet run --project Blazor_Server_Demos_NET8.csproj
```

To build only: `dotnet build Blazor_Server_Demos_NET8.csproj -c Release`. Replace `NET8` with `NET10` or `NET11` for those SDKs. A solution file for each version is also included.

## Run the Blazor WebAssembly app

Run the host project. It serves the client.

```bash
cd Blazor-WASM-Demos/Blazor_WASM_Demos
dotnet run --project Blazor_WASM_Demos_NET8.csproj
```

To build only: `dotnet build Blazor_WASM_Demos_NET8.csproj -c Release`. Replace `NET8` with `NET10` or `NET11` as needed.

Both apps share the page, service and style files in `Blazor-Server-Demos/`, so keep both folders together.

## Provider keys

Copy `.env.example` to `.env`, fill in one provider, and set those values as environment variables before you run the app (for example `export OPENAI_API_KEY=...`, or `dotnet user-secrets`). You can also connect a provider from the dialog in the app header. Keys stay on the server and never reach the browser. Do not commit your `.env`.

## Syncfusion license

These demos use Syncfusion components and need a Syncfusion license. You can get a free trial or a community license at [syncfusion.com](https://www.syncfusion.com/). To remove the trial banner, set your key in the `licenseKey` variable at the top of `Program.cs` of the project you run:

- `Blazor-Server-Demos/Program.cs`
- `Blazor-WASM-Demos/Blazor_WASM_Demos/Program.cs`
- `Blazor-WASM-Demos/Blazor_WASM_Demos.Client/Program.cs`

A key in the WebAssembly client is visible to browser users. Do not commit your key.
