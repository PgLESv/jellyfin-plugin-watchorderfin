using System;
using System.Linq;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// Registers an index.html transformation with the File Transformation plugin
/// (https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) so jellyfin-web loads client.js.
/// </summary>
public class ScriptInjector : IHostedService
{
    private const string ScriptTag = "<script defer src=\"../WatchOrder/client.js\"></script>";

    private readonly ILogger<ScriptInjector> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScriptInjector"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public ScriptInjector(ILogger<ScriptInjector> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Callback invoked by File Transformation with the current index.html.
    /// </summary>
    /// <param name="payload">The file contents.</param>
    /// <returns>The transformed contents.</returns>
    public static string TransformIndexHtml(PatchRequestPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var html = payload.Contents ?? string.Empty;
        return html.Contains(ScriptTag, StringComparison.Ordinal)
            ? html
            : html.Replace("</body>", ScriptTag + "</body>", StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // File Transformation is another plugin in its own load context: reach it by reflection, no compile-time reference
        var ftAssembly = AssemblyLoadContext.All
            .SelectMany(c => c.Assemblies)
            .FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.FileTransformation");
        var register = ftAssembly?.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface")?.GetMethod("RegisterTransformation");
        if (register is null)
        {
            _logger.LogWarning("Watchorderfin: File Transformation plugin not found, the Watch Order button will not be injected. Install it or load ../WatchOrder/client.js another way");
            return Task.CompletedTask;
        }

        // RegisterTransformation takes a Newtonsoft JObject; build it from the Newtonsoft that File Transformation itself loaded
        var newtonsoft = (AssemblyLoadContext.GetLoadContext(ftAssembly!)?.Assemblies ?? [])
            .Concat(AssemblyLoadContext.All.SelectMany(c => c.Assemblies))
            .FirstOrDefault(a => a.GetName().Name == "Newtonsoft.Json");
        var parse = newtonsoft?.GetType("Newtonsoft.Json.Linq.JObject")?.GetMethod("Parse", [typeof(string)]);
        if (parse is null)
        {
            _logger.LogWarning("Watchorderfin: Newtonsoft.Json not found next to File Transformation, cannot register");
            return Task.CompletedTask;
        }

        var json = JsonSerializer.Serialize(new
        {
            id = Plugin.Instance?.Id ?? Guid.Empty,
            fileNamePattern = "index.html",
            callbackAssembly = typeof(ScriptInjector).Assembly.FullName,
            callbackClass = typeof(ScriptInjector).FullName,
            callbackMethod = nameof(TransformIndexHtml),
        });
        register.Invoke(null, [parse.Invoke(null, [json])]);
        _logger.LogInformation("Watchorderfin: client script registered with File Transformation");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
