# email-validation.org for Semantic Kernel (.NET)

A Semantic Kernel plugin, `email_validation`, with one function, `validate_email`, that lets an agent check whether an
email address can receive mail, with the customer's own email-validation.org API key. Built on our .NET SDK
(`EmailValidation.Sdk` on NuGet) and `Microsoft.SemanticKernel.Core` 1.83.0, for .NET 8 and .NET 10.

The guide: https://email-validation.org/docs/guides/semantic-kernel/

Licence: MIT (see `LICENSE`).

Microsoft calls Microsoft Agent Framework the successor to Semantic Kernel. It says Semantic Kernel 1.x keeps
getting critical bug and security fixes, while most new features go to Agent Framework
(https://devblogs.microsoft.com/agent-framework/semantic-kernel-and-microsoft-agent-framework/). This plugin is for
apps that run Semantic Kernel today.

## Install

```bash
dotnet add package EmailValidation.SemanticKernel
```

The next build fetches `Microsoft.SemanticKernel.Core` (1.83.0 or the later 1.x your app uses; MIT) and our .NET SDK
`EmailValidation.Sdk` (MIT) from nuget.org.

Tested with `Microsoft.SemanticKernel.Core` 1.83.0 (the latest release on 2026-12-05) on .NET 10, against a stubbed
copy of our API. The .NET 8 target builds; its tests were not run on .NET 8 for this release.

Set your API key in the environment as `EV_API_KEY` (never in code). A key with the default "Validate addresses"
permission is enough.

## Quick start

```csharp
using EmailValidation.SemanticKernel;
using Microsoft.SemanticKernel;

public static class Quickstart
{
    public static async Task<string> CheckAsync(EmailValidationPluginOptions options)
    {
        var builder = Kernel.CreateBuilder();
        builder.Plugins.AddEmailValidation(options);
        Kernel kernel = builder.Build();

        FunctionResult result = await kernel.InvokeAsync(
            EmailValidationPlugin.PluginName,
            EmailValidationPlugin.FunctionName,
            new KernelArguments { ["email"] = "accepted@sandbox.email-validation.org" });
        return result.GetValue<string>()!;  // {"email":"accepted@sandbox.email-validation.org","status":"valid",...}
    }
}
```

`new EmailValidationPluginOptions()` reads the key from `EV_API_KEY`. Addresses at `sandbox.email-validation.org` are
the API's documented test addresses: they answer at once and are free.

## In an agent

Add the plugin to the kernel your chat model uses and let the model call functions, for example with Semantic
Kernel's OpenAI connector (`Microsoft.SemanticKernel.Connectors.OpenAI`, not a dependency of this plugin):

```csharp
using EmailValidation.SemanticKernel;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Connectors.OpenAI;

string modelId = Environment.GetEnvironmentVariable("OPENAI_MODEL")!;  // any OpenAI chat model with tool calling
string openAiKey = Environment.GetEnvironmentVariable("OPENAI_KEY")!;  // your OpenAI API key (any name you like)
var builder = Kernel.CreateBuilder();
builder.AddOpenAIChatCompletion(modelId, openAiKey);
builder.Plugins.AddEmailValidation();  // the key from EV_API_KEY
Kernel kernel = builder.Build();

var settings = new OpenAIPromptExecutionSettings { FunctionChoiceBehavior = FunctionChoiceBehavior.Auto() };
FunctionResult reply = await kernel.InvokePromptAsync(
    "Can I send to accepted@sandbox.email-validation.org?", new KernelArguments(settings));
Console.WriteLine(reply);
```

`FunctionChoiceBehavior.Auto()` lets the model choose the function and has Semantic Kernel run it.
`kernel.ImportEmailValidation(options, "name")` adds the plugin to a kernel you already built.

## What the model sees and gets back

- **Function** `validate_email` of the plugin `email_validation`. The model sees it as
  `email_validation-validate_email` through `AddOpenAIChatCompletion`, and as `email_validation_validate_email`
  through the chat-client connectors (`AddOpenAIChatClient` and the like). A description that names the five statuses
  (`valid`, `invalid`, `catch_all`, `unknown`, `disposable`), says `unknown` is not `invalid` and tells the model never
  to guess a status; one required string argument, `email`. The `CancellationToken` is Semantic Kernel's, not the
  model's.
- **A result:** the API's validation result as compact JSON text (`status`, `reason`, `action`, `did_you_mean`, …;
  a field the API sent as null is left out).
- **A check that did not finish:** JSON with one `error` object and no `status` field (`code`, our own `message`,
  `address_checked: false`, `can_retry`, `retry_after_seconds`, `http_status`, `request_id`), so a failed check is
  never read as a verdict. The function never throws for a failed check (Semantic Kernel would hand the exception's
  message to the model); a missing `email` argument is refused by Semantic Kernel before the plugin runs. Text that is not one
  email address sends nothing and gets the code `not_an_address`.
- Each completed check uses one credit of the account whose API key the plugin is configured with (not the person
  chatting with the agent); `unknown` results are free. After a `timeout`, a `connection_error` or an
  `unexpected_response` the message also says the request may still have reached the service and used a credit.
  `can_retry` is false then, and the model is told not to repeat the check by itself.

## Settings (`EmailValidationPluginOptions`)

| Option | Default | |
|---|---|---|
| `ApiKey` | the `EV_API_KEY` environment variable | your API key, with the "Validate addresses" permission; required (one of the two) |
| `BaseUrl` | `EV_BASE_URL`, else `https://api.email-validation.org` | `https://api-eu.email-validation.org` for EU data residency, the same key. Only our two hosts (plain `http://` only to `localhost`, `127.0.0.1` or `[::1]`, for a local stand-in): the key is never sent anywhere else. Set but empty or blank (an empty `EV_BASE_URL` too): refused (`base_url_empty`), never the US endpoint; only an absent one is the default |
| `CheckTimeoutSeconds` | `10` | seconds our API may spend on the check (5 to 15; a slower check comes back `unknown`, reason `timeout`, free) |
| `Timeout` | 15 s | how long the plugin waits for the answer (above `CheckTimeoutSeconds`) |
| `Transport` | the SDK's `HttpClientTransport` | a proxy, or a test's stub (not disposed by the plugin) |

Each call is one attempt: nothing is retried, so the model (or your code) decides whether to try again. A missing key,
a wrong endpoint or a timeout out of range throws `ArgumentException` when the plugin is added, before any model call.
The plugin is `IDisposable`: after `Dispose()` a call throws `ObjectDisposedException` and sends nothing, so make a
new plugin. Semantic Kernel never disposes it for you.

## Privacy

The plugin sends only the address, in the body of a `POST` to our API, and to no other host. The key never shows in the
plugin's `ToString`, its results or errors, and the plugin logs nothing. Your chat model's provider receives the
conversation, so the address and our result too, under its own terms.

Semantic Kernel's logs and traces can hold the checked address in three places, all off by default:

- logs at `Trace` level only: Semantic Kernel's hold a function's arguments and result, and with its chat-client
  connectors Microsoft.Extensions.AI's hold the messages;
- its sensitive OpenTelemetry diagnostics, on with the switch
  `Microsoft.SemanticKernel.Experimental.GenAI.EnableOTelDiagnosticsSensitive` or the environment variable
  `SEMANTICKERNEL_EXPERIMENTAL_GENAI_ENABLE_OTEL_DIAGNOSTICS_SENSITIVE=true`: tool arguments and results
  (`gen_ai.tool.call.arguments`, `gen_ai.tool.call.result`) and the messages, in spans your OpenTelemetry exporter
  sends wherever you point it. The non-sensitive switch (`Microsoft.SemanticKernel.Experimental.GenAI.EnableOTelDiagnostics`,
  `SEMANTICKERNEL_EXPERIMENTAL_GENAI_ENABLE_OTEL_DIAGNOSTICS`) records model names and token counts, no content;
- with Semantic Kernel's chat-client connectors (`AddOpenAIChatClient` and the like), Microsoft.Extensions.AI's
  OpenTelemetry layer: when its `EnableSensitiveData` is on, its spans hold the messages and the tool arguments and
  results (`gen_ai.tool.call.arguments`, `gen_ai.tool.call.result`). It is on by default only with
  `OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT=true`, and also whenever your code sets it, for example in the
  `openTelemetryConfig` callback of `AddOpenAIChatClient`.

Keep them off in production, or keep those logs and traces where the addresses may be.

## End access

Remove the package (`dotnet remove package EmailValidation.SemanticKernel`) and the
`AddEmailValidation` call, then revoke the key on the API keys page (https://email-validation.org/app/api-keys/).
