using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Oidc.Web;

/// <summary>
/// Adds the sign-in button to the web client's login page.
///
/// The button lives in a small script served at <c>/sso/login.js</c>. The
/// script tag is injected into <c>index.html</c> at serve time through the
/// File Transformation plugin when that plugin is installed. This class keeps
/// the injection optional: without File Transformation the page is served
/// unchanged and the administrator can add the same script tag by hand.
///
/// File Transformation is loaded into its own assembly load context, so it is
/// reached by reflection and the payload object is built with the
/// <c>JObject</c> type from that plugin's own Newtonsoft assembly.
/// </summary>
public static class LoginButton
{
    /// <summary>
    /// The transformation id registered with File Transformation. It is ours,
    /// so no other plugin can remove it.
    /// </summary>
    public static readonly Guid TransformationId = Guid.Parse("5b0f2c6e-8a41-4d3b-9d7a-2f1c9e4b7a10");

    /// <summary>
    /// The served file the injection applies to. File Transformation matches
    /// the path relative to <c>/web/</c>. This has to be the literal file name,
    /// not a regex: File Transformation keys its registrations by the pattern
    /// string, and when a request comes in it runs the list stored under the
    /// exact path and only falls back to regex matching when no exact key
    /// exists. Other plugins (Media Bar, Plugin Pages, Home Screen Sections)
    /// register the literal <c>index.html</c>, so an anchored regex for the
    /// same page is registered, logged, and then never called.
    /// </summary>
    public const string FileNamePattern = "index.html";

    /// <summary>
    /// The tag inserted before <c>&lt;/body&gt;</c>. The marker makes the
    /// injection idempotent and easy to find in the served page.
    /// </summary>
    public const string ScriptTag = "<!-- oidc-login-button --><script src=\"/sso/login.js\" defer></script>";

    private static readonly object Gate = new();
    private static int _registered;

    /// <summary>
    /// Gets a value indicating whether the transformation is registered with
    /// File Transformation right now.
    /// </summary>
    public static bool IsRegistered => Volatile.Read(ref _registered) == 1;

    /// <summary>
    /// Checks whether the File Transformation plugin is loaded.
    /// </summary>
    /// <returns>True when it can be registered against.</returns>
    public static bool IsFileTransformationAvailable()
    {
        var assembly = FindFileTransformationAssembly();
        return assembly is not null
            && assembly.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface") is not null;
    }

    /// <summary>
    /// Registers the index.html transformation, if File Transformation is
    /// loaded. Safe to call repeatedly and from several threads.
    /// </summary>
    /// <param name="log">Logger for the one-line outcome.</param>
    /// <returns>True when the transformation is registered.</returns>
    public static bool TryRegister(ILogger log)
    {
        if (IsRegistered)
        {
            return true;
        }

        lock (Gate)
        {
            if (IsRegistered)
            {
                return true;
            }

            try
            {
                var assembly = FindFileTransformationAssembly();
                var interfaceType = assembly?.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface");
                var register = interfaceType?
                    .GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "RegisterTransformation" && m.GetParameters().Length == 1);
                if (register is null)
                {
                    log.LogInformation("File Transformation was not found; the login-page button is not injected");
                    return false;
                }

                var parameterType = register.GetParameters()[0].ParameterType;
                var parse = parameterType.GetMethod(
                    "Parse",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(string) },
                    null);
                if (parse is null)
                {
                    log.LogWarning("File Transformation uses an unexpected payload type; the login-page button is not injected");
                    return false;
                }

                // The property names are the ones File Transformation documents
                // for RegisterTransformation. callbackAssembly is our own
                // assembly (including the version), resolved when index.html is
                // served.
                var payloadJson = JsonSerializer.Serialize(new
                {
                    id = TransformationId,
                    fileNamePattern = FileNamePattern,
                    callbackAssembly = typeof(LoginButton).Assembly.FullName,
                    callbackClass = typeof(LoginButton).FullName,
                    callbackMethod = nameof(TransformIndexHtml),
                });
                var payload = parse.Invoke(null, new object[] { payloadJson });
                register.Invoke(null, new[] { payload });

                Volatile.Write(ref _registered, 1);
                log.LogInformation(
                    "Registered the login-page button with File Transformation ({Pattern})",
                    FileNamePattern);
                return true;
            }
            catch (Exception ex)
            {
                log.LogWarning("Could not register the login-page button with File Transformation: {Type}", ex.GetType().Name);
                return false;
            }
        }
    }

    /// <summary>
    /// Removes the transformation when the setting is turned off. File
    /// Transformation 3.0.3.0 supports this; older versions do not, and then
    /// the callback simply stops injecting anything because it reads the
    /// current setting on every request.
    /// </summary>
    /// <param name="log">Logger.</param>
    /// <returns>True when nothing is registered afterwards.</returns>
    public static bool TryUnregister(ILogger log)
    {
        lock (Gate)
        {
            if (!IsRegistered)
            {
                return true;
            }

            try
            {
                var assembly = FindFileTransformationAssembly();
                var interfaceType = assembly?.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface");
                var remove = interfaceType?
                    .GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "RemoveTransformation"
                        && m.GetParameters().Length == 1
                        && m.GetParameters()[0].ParameterType == typeof(Guid));
                if (remove is null)
                {
                    log.LogInformation(
                        "File Transformation does not support removing a transformation; the login-page button "
                        + "stays registered and injects nothing while the setting is off");
                    return false;
                }

                remove.Invoke(null, new object[] { TransformationId });
                Volatile.Write(ref _registered, 0);
                log.LogInformation("Removed the login-page button transformation from File Transformation");
                return true;
            }
            catch (Exception ex)
            {
                log.LogWarning("Could not remove the login-page button transformation: {Type}", ex.GetType().Name);
                return false;
            }
        }
    }

    /// <summary>
    /// The callback File Transformation invokes for index.html. It is static
    /// and has exactly one parameter, which is what the plugin supports.
    /// </summary>
    /// <param name="payload">The file being served.</param>
    /// <returns>The page, with the script tag when the setting is on.</returns>
    public static string TransformIndexHtml(TransformationPayload? payload)
    {
        var html = payload?.Contents ?? string.Empty;
        var enabled = OidcPlugin.Instance?.Configuration.ShowLoginButton == true;
        return Inject(html, enabled);
    }

    /// <summary>
    /// Inserts the script tag before the closing body tag. Pure and
    /// idempotent, so it is safe to call for every request.
    /// </summary>
    /// <param name="html">The page.</param>
    /// <param name="enabled">Whether the administrator enabled the button.</param>
    /// <returns>The page, unchanged unless it should get the tag.</returns>
    public static string Inject(string? html, bool enabled)
    {
        if (!enabled || string.IsNullOrEmpty(html))
        {
            return html ?? string.Empty;
        }

        if (html.Contains("/sso/login.js", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        var body = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (body < 0)
        {
            return html;
        }

        return html.Insert(body, ScriptTag + "\n");
    }

    private static Assembly? FindFileTransformationAssembly()
    {
        try
        {
            return AssemblyLoadContext.All
                .SelectMany(context => context.Assemblies)
                .FirstOrDefault(assembly => assembly.FullName?.Contains(
                    ".FileTransformation",
                    StringComparison.OrdinalIgnoreCase) == true);
        }
        catch (Exception)
        {
            // An unloaded plugin context can throw while enumerating; treat it
            // as "not installed".
            return null;
        }
    }

    /// <summary>
    /// The object File Transformation deserializes the callback argument into.
    /// The property name matches its <c>{"contents": "..."}</c> payload.
    /// </summary>
    public sealed class TransformationPayload
    {
        /// <summary>Gets or sets the current contents of the requested file.</summary>
        public string? Contents { get; set; }
    }
}
