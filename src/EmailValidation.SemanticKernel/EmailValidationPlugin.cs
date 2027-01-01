using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.SemanticKernel;

namespace EmailValidation.SemanticKernel;

/// <summary>
/// The Semantic Kernel plugin: one function, <c>validate_email</c>, that checks one address per call through
/// <c>POST /v1/validate</c> with the customer's own API key.
/// </summary>
/// <remarks>
/// It calls the API through our .NET SDK (<c>EmailValidation.Sdk</c>), which builds the request and keeps the key out
/// of every <c>ToString</c> and error. This class adds what the model needs: the name, description and argument, one
/// attempt per call (no retries), our two origins only, and an error result the model can read. The function never
/// throws for a failed check: Semantic Kernel would hand the exception's message to the model and its logs.
/// </remarks>
public sealed class EmailValidationPlugin : IDisposable
{
    /// <summary>The plugin's default name.</summary>
    public const string PluginName = "email_validation";

    /// <summary>The function's name.</summary>
    public const string FunctionName = "validate_email";

    /// <summary>The package version, sent in the User-Agent.</summary>
    public const string Version = "1.1.7";

    /// <summary>The User-Agent every request carries.</summary>
    public static readonly string UserAgent =
        $"email-validation-semantic-kernel/{Version} (email-validation-dotnet/{EmailValidationClient.SdkVersion})";

    private static readonly Regex Loopback = new(
        @"^http://(?:localhost|127\.0\.0\.1|\[::1\])(?::[0-9]+)?\z", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions ResultJson = new(Messages.Json)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly EmailValidationClient _client;
    // only to keep answers that quote it away from the model (KeyEcho)
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly string _key;
    private readonly int _checkTimeout;
    private readonly TimeSpan _timeout;

    /// <summary>Creates the plugin.</summary>
    /// <param name="options">The key (else <c>EV_API_KEY</c>), the endpoint (else <c>EV_BASE_URL</c>, else the US one),
    /// the timeouts; see <see cref="EmailValidationPluginOptions"/>.</param>
    /// <exception cref="ArgumentException">No key, an endpoint other than our two (plain <c>http://</c> only to
    /// localhost), an endpoint that is set but empty or blank (<c>base_url_empty</c>; only an absent one is the US
    /// endpoint), or timeouts out of range.</exception>
    public EmailValidationPlugin(EmailValidationPluginOptions? options = null)
        : this(options, Environment.GetEnvironmentVariable)
    {
    }

    /// <summary>The constructor with <paramref name="env"/> as the environment (the tests give their own).</summary>
    internal EmailValidationPlugin(EmailValidationPluginOptions? options, Func<string, string?> env)
    {
        options ??= new EmailValidationPluginOptions();
        var key = options.ApiKey ?? env("EV_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("email-validation: no API key; set EV_API_KEY or ApiKey.", nameof(options));
        // only an absent BaseUrl and EV_BASE_URL mean the US endpoint: one that is set but empty or blank is refused
        // (base_url_empty), so an EU setup whose setting came through empty never sends an address to the US
        var origin = CheckedOrigin(options.BaseUrl ?? env("EV_BASE_URL") ?? EmailValidationClient.DefaultBaseUrl,
            options.BaseUrl is null ? "EV_BASE_URL" : "BaseUrl");
        if (options.CheckTimeoutSeconds is < 5 or > 15)
            throw new ArgumentException("email-validation: CheckTimeoutSeconds must be from 5 to 15.", nameof(options));
        if (options.Timeout <= TimeSpan.FromSeconds(options.CheckTimeoutSeconds))
            throw new ArgumentException("email-validation: Timeout must be above CheckTimeoutSeconds.", nameof(options));

        _key = key;
        _checkTimeout = options.CheckTimeoutSeconds;
        _timeout = options.Timeout;
        var inner = options.Transport ?? (IEmailValidationTransport)new HttpClientTransport();
        _ownedTransport = options.Transport is null ? inner as IDisposable : null;
        // one attempt per call: the model (or your code) decides whether to try again
        _client = new EmailValidationClient(key, new EmailValidationClientOptions
        {
            BaseUrl = origin,
            Timeout = _timeout,
            MaxRetries = 0,
            Transport = new TaggedTransport(inner, origin),
        });
    }

    private readonly IDisposable? _ownedTransport;
    private volatile bool _disposed;

    /// <summary>The endpoint the plugin sends checks to.</summary>
    public string BaseUrl => _client.BaseUrl;

    /// <summary>Checks one email address. Never throws for a failed check: the result is then an <c>error</c> object.</summary>
    /// <param name="email">The address to check.</param>
    /// <param name="cancellationToken">Cancels the call (Semantic Kernel passes the invocation's token).</param>
    /// <returns>The API's validation result as JSON text, or <c>{"error": {…}}</c> when the address was not checked.</returns>
    /// <exception cref="ObjectDisposedException">The plugin was disposed (nothing is sent; make a new one).</exception>
    [KernelFunction(FunctionName)]
    [Description(Messages.Description)]
    [return: Description(Messages.ReturnDescription)]
    public async Task<string> ValidateEmailAsync(
        [Description(Messages.EmailDescription)] string email,
        CancellationToken cancellationToken = default)
    {
        // a disposed plugin sends nothing: its closed connections would otherwise fail in a way no result describes
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (email is null) return Messages.InvalidArguments();
        if (Messages.OneAddress(email) is not { } address) return Messages.NotAnAddress();
        ValidationResult result;
        try
        {
            result = await _client.ValidateAsync(address, new ValidateOptions { TimeoutSeconds = _checkTimeout },
                cancellationToken).ConfigureAwait(false);
        }
        catch (EmailValidationException error)
        {
            return Messages.FromError(error, _timeout.TotalSeconds, _key);
        }
        // a 200 whose body is not a result (no status of the five), or is about another address, is no verdict on this one
        if (!Messages.Statuses.Contains(result.Status) || !KeyEcho.IsAbout(result.Email, result.Reason, email)) return Messages.NotAResult();
        // only what our API says reaches the model, and nothing that quotes the key (a proxy in front of our API could write
        // anything)
        var json = JsonSerializer.SerializeToNode(result, ResultJson)!.AsObject();
        return KeyEcho.Result(json, _key, email).ToJsonString(ResultJson);
    }

    /// <summary>Closes the connections the plugin opened (not a transport you passed).</summary>
    public void Dispose()
    {
        _disposed = true;
        _client.Dispose();
        _ownedTransport?.Dispose();
    }

    /// <inheritdoc/>
    public override string ToString() => $"EmailValidationPlugin(BaseUrl = {BaseUrl})";

    internal static string CheckedOrigin(string baseUrl, string setting = "BaseUrl")
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new ArgumentException(
                $"email-validation: {setting} is set but empty (base_url_empty); unset it to use "
                + $"{EmailValidationClient.DefaultBaseUrl}, or set it to {EmailValidationClient.EuBaseUrl} for EU data "
                + "residency.", nameof(baseUrl));
        var url = baseUrl.TrimEnd('/');
        if (url == EmailValidationClient.DefaultBaseUrl || url == EmailValidationClient.EuBaseUrl)
            return url;
        // http://localhost:80 is http://localhost: the form Uri gives the request URLs the origin check compares
        if (Loopback.IsMatch(url)) return new Uri(url).GetLeftPart(UriPartial.Authority);
        throw new ArgumentException(
            $"email-validation: BaseUrl must be {EmailValidationClient.DefaultBaseUrl} or {EmailValidationClient.EuBaseUrl} "
            + "(plain http only to localhost, for local testing).", nameof(baseUrl));
    }
}

/// <summary>Names this package in the User-Agent and lets requests reach only the configured origin.</summary>
internal sealed class TaggedTransport(IEmailValidationTransport inner, string origin) : IEmailValidationTransport
{
    public Task<TransportResponse> SendAsync(TransportRequest request, CancellationToken cancellationToken)
    {
        if (!request.Url.AbsoluteUri.StartsWith(origin + "/", StringComparison.Ordinal))
            throw new InvalidOperationException("email-validation: refusing to send the API key to another host.");
        var headers = request.Headers
            .Where(h => !string.Equals(h.Key, "user-agent", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(h => h.Key, h => h.Value);
        headers["user-agent"] = EmailValidationPlugin.UserAgent;
        var tagged = new TransportRequest(request.Method, request.Url, headers, request.Body, request.Timeout,
            request.StreamResponse, request.OnProgress);
        return inner.SendAsync(tagged, cancellationToken);
    }
}
