using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Generates default namespace and type boilerplate when creating a new <c>.cs</c> file.
/// </summary>
public sealed class CSharpFileTemplateProvider : IFileTemplateProvider
{
    public string? CreateInitialContent(string filePath, string? workspaceRoot = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            !filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return CSharpNamespaceHelper.BuildFileTemplate(filePath, workspaceRoot);
    }
}
