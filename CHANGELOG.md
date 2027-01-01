# Changelog

## [1.1.7] - 2027-01-01

- An answer about another address than the one that was asked is no result: the check ends with the error
  `unexpected_response`, and nothing is remembered. Before, its verdict was told for the address that was asked. Our
  API does not send such an answer.
- A suggested address (`did_you_mean`) may have a domain in any alphabet, such as `bücher.example`. Please update to
  1.1.7.

## [1.1.6] - 2027-01-01

- The instructions in the download now install the package from NuGet. No change in the code. Please update to
  1.1.6.

## [1.1.5] - 2026-12-31

- Security fixes. Please update to 1.1.5.
- It takes our .NET SDK 1.2.2 from nuget.org (`EmailValidation.Sdk`), which was 1.2.1 before.

## [1.1.4] - 2026-12-28

- Security fixes. Please update to 1.1.4.
- It takes our .NET SDK 1.2.1 from nuget.org (`EmailValidation.Sdk`), which was 1.1.0 before.

## [1.1.3] - 2026-12-26

- A check without an answer, or with one that cannot be read, has `can_retry` false: it may have used a credit.
- The message tells the model not to repeat such a check by itself.

## [1.1.2] - 2026-12-26

- Security fixes. Please update to 1.1.2.

## [1.1.1] - 2026-12-25

- Security fixes. Please update to 1.1.1.
- `reason` can be null: for a word that our API does not have.

## [1.1.0] - 2026-12-19

- Security fixes. Please update to 1.1.0. An endpoint that is set but empty or blank (`BaseUrl` or `EV_BASE_URL`) is
  now refused: unset it or give an endpoint.

## [1.0.1] - 2026-12-10

- Security fixes. Now needs `System.Text.Json` 10.0.16, which the project brings. On .NET 10, update the .NET 10
  runtime to 10.0.16 or later.

## [1.0.0] - 2026-12-05

- `EmailValidationPlugin` for Semantic Kernel (.NET 8 and 10, `Microsoft.SemanticKernel.Core` 1.83.0 or later 1.x):
  one `[KernelFunction]`, `validate_email`, that checks one address per call through `POST /v1/validate` on our .NET
  SDK, the API key from `EV_API_KEY` or `ApiKey`, the US or EU endpoint only, one attempt per call, JSON text back and
  an error result (never a thrown error) for a check that does not finish; `AddEmailValidation` and
  `ImportEmailValidation` add it to a kernel. A disposed plugin throws `ObjectDisposedException` and sends nothing.
  The project keeps its own package versions under Central Package Management.
