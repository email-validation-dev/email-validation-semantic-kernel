using Microsoft.SemanticKernel;

namespace EmailValidation.SemanticKernel;

/// <summary>Settings of <see cref="EmailValidationPlugin"/>.</summary>
public sealed class EmailValidationPluginOptions
{
    /// <summary>Your API key, with the "Validate addresses" permission (default: the <c>EV_API_KEY</c> environment variable).</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// <c>https://api.email-validation.org</c> (default; else the <c>EV_BASE_URL</c> environment variable) or
    /// <c>https://api-eu.email-validation.org</c> for EU data residency, the same key. Only those two (plain
    /// <c>http://</c> only to localhost, 127.0.0.1 or [::1], for local testing): the key is never sent anywhere else.
    /// Set but empty or blank (an empty <c>EV_BASE_URL</c> too) is refused (<c>base_url_empty</c>), never the US one.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>Seconds our API may spend on a check, 5 to 15 (default 10; a slower check comes back <c>unknown</c>, free).</summary>
    public int CheckTimeoutSeconds { get; set; } = 10;

    /// <summary>How long the plugin waits for the answer (default 15 s; above <see cref="CheckTimeoutSeconds"/>).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Replaces the SDK's HTTP transport (a proxy, or a test's stub). Not disposed by the plugin.</summary>
    public IEmailValidationTransport? Transport { get; set; }
}

/// <summary>Adds the plugin to a kernel.</summary>
public static class EmailValidationKernelExtensions
{
    /// <summary>Adds the <c>email_validation</c> plugin (one function, <c>validate_email</c>) to a kernel builder.</summary>
    /// <example><code>builder.Plugins.AddEmailValidation();  // the key from EV_API_KEY</code></example>
    public static IKernelBuilderPlugins AddEmailValidation(this IKernelBuilderPlugins plugins,
        EmailValidationPluginOptions? options = null, string pluginName = EmailValidationPlugin.PluginName)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        // made here, so a missing key or a wrong endpoint fails at startup, not at the model's first call
        var plugin = new EmailValidationPlugin(options);
        return plugins.AddFromObject(plugin, pluginName);
    }

    /// <summary>Adds the <c>email_validation</c> plugin to an existing kernel and returns it.</summary>
    public static KernelPlugin ImportEmailValidation(this Kernel kernel, EmailValidationPluginOptions? options = null,
        string pluginName = EmailValidationPlugin.PluginName)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return kernel.ImportPluginFromObject(new EmailValidationPlugin(options), pluginName);
    }
}
