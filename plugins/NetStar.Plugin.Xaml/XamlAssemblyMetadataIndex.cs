using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;

namespace NetStar.Plugin.Xaml;

public sealed record IndexedXamlProperty(
    string Name,
    string TypeName,
    string OwnerFullName,
    string? Summary = null,
    bool IsAttached = false);

public sealed record IndexedXamlType(
    string Name,
    string Namespace,
    string FullName,
    string? BaseTypeFullName,
    string? BaseTypeShortName,
    string AssemblyName,
    bool IsEnum,
    bool IsAbstract,
    IReadOnlyList<IndexedXamlProperty> Properties,
    IReadOnlyList<IndexedXamlProperty> AttachedProperties,
    IReadOnlyList<string> EnumValues,
    string? Summary = null);

/// <summary>
/// Read-only metadata indexer powered by <see cref="System.Reflection.Metadata"/>.
/// Discovers NuGet reference assemblies from <c>obj/project.assets.json</c> (plus optional project <c>bin/</c> outputs),
/// reads <c>[XmlnsDefinition]</c> mappings, public control types, properties, attached properties, enum values,
/// and sibling XML documentation (<c>.xml</c>) without executing or loading any assembly into the runtime.
/// </summary>
public sealed class XamlAssemblyMetadataIndex
{
    private static readonly ConcurrentDictionary<string, CachedProjectIndex> ProjectCache =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed record CachedProjectIndex(DateTime AssetsWriteUtc, long AssetsLength, XamlAssemblyMetadataIndex Index);

    private readonly Dictionary<string, List<IndexedXamlType>> _typesByFullName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<IndexedXamlType>> _typesByShortName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<IndexedXamlType>> _typesByClrNamespace = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _xmlToClrNamespaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IndexedXamlType> _enumsByShortName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _xmlDocs = new(StringComparer.Ordinal);

    public int TypeCount => _typesByFullName.Count;
    public int XmlNamespaceCount => _xmlToClrNamespaces.Count;

    public static XamlAssemblyMetadataIndex? ForDocument(string? xamlFilePath)
    {
        if (string.IsNullOrWhiteSpace(xamlFilePath))
        {
            return null;
        }

        var projectDir = FindProjectDirectory(Path.GetDirectoryName(xamlFilePath));
        if (projectDir is null)
        {
            return null;
        }

        var assetsPath = Path.Combine(projectDir, "obj", "project.assets.json");
        if (!File.Exists(assetsPath))
        {
            return null;
        }

        try
        {
            var fileInfo = new FileInfo(assetsPath);
            if (ProjectCache.TryGetValue(projectDir, out var cached) &&
                cached.AssetsWriteUtc == fileInfo.LastWriteTimeUtc &&
                cached.AssetsLength == fileInfo.Length)
            {
                return cached.Index;
            }

            var assemblies = DiscoverAssembliesFromAssets(assetsPath);
            var index = BuildFromAssemblies(assemblies);
            ProjectCache[projectDir] = new CachedProjectIndex(fileInfo.LastWriteTimeUtc, fileInfo.Length, index);
            return index;
        }
        catch
        {
            return null;
        }
    }

    public static XamlAssemblyMetadataIndex BuildFromAssemblies(IEnumerable<string> assemblyPaths)
    {
        var index = new XamlAssemblyMetadataIndex();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dllPath in assemblyPaths)
        {
            if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
            {
                continue;
            }

            var fileName = Path.GetFileName(dllPath);
            if (!seenFiles.Add(fileName))
            {
                continue;
            }

            index.LoadXmlDocsForAssembly(dllPath);
            index.IndexAssembly(dllPath);
        }

        return index;
    }

    public IReadOnlyList<IndexedXamlType> GetTypesForXmlNamespace(string? xmlNamespace, string? prefixFilter = null)
    {
        if (string.IsNullOrWhiteSpace(xmlNamespace))
        {
            return [];
        }

        var clrNamespaces = ResolveClrNamespaces(xmlNamespace);
        if (clrNamespaces.Count == 0)
        {
            return [];
        }

        var results = new List<IndexedXamlType>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var clrNs in clrNamespaces)
        {
            if (!_typesByClrNamespace.TryGetValue(clrNs, out var types))
            {
                continue;
            }

            foreach (var type in types)
            {
                if (type.IsEnum || type.IsAbstract)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(prefixFilter) &&
                    !type.Name.Contains(prefixFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (seen.Add(type.FullName))
                {
                    results.Add(type);
                }
            }
        }

        return results;
    }

    public IndexedXamlType? FindType(string nameOrFullName, string? xmlNamespace = null)
    {
        if (string.IsNullOrWhiteSpace(nameOrFullName))
        {
            return null;
        }

        if (_typesByFullName.TryGetValue(nameOrFullName, out var byFull) && byFull.Count > 0)
        {
            return byFull[0];
        }

        if (!string.IsNullOrWhiteSpace(xmlNamespace))
        {
            foreach (var clrNs in ResolveClrNamespaces(xmlNamespace))
            {
                var candidate = string.IsNullOrEmpty(clrNs) ? nameOrFullName : $"{clrNs}.{nameOrFullName}";
                if (_typesByFullName.TryGetValue(candidate, out var list) && list.Count > 0)
                {
                    return list[0];
                }
            }
        }

        return _typesByShortName.TryGetValue(nameOrFullName, out var byShort) && byShort.Count > 0
            ? byShort[0]
            : null;
    }

    public IReadOnlyList<IndexedXamlProperty> GetAllProperties(string elementName, string? xmlNamespace = null)
    {
        var type = FindType(elementName, xmlNamespace);
        if (type is null)
        {
            return [];
        }

        var result = new List<IndexedXamlProperty>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var visitedTypes = new HashSet<string>(StringComparer.Ordinal);
        var current = type;
        var depth = 0;

        while (current is not null && depth < 24 && visitedTypes.Add(current.FullName))
        {
            foreach (var prop in current.Properties)
            {
                if (seen.Add(prop.Name))
                {
                    result.Add(prop);
                }
            }

            if (string.IsNullOrEmpty(current.BaseTypeFullName) || current.BaseTypeFullName == "System.Object")
            {
                break;
            }

            current = FindType(current.BaseTypeFullName) ??
                      (string.IsNullOrEmpty(current.BaseTypeShortName) ? null : FindType(current.BaseTypeShortName));
            depth++;
        }

        return result;
    }

    public IReadOnlyList<IndexedXamlProperty> GetAttachedProperties(string ownerName, string? xmlNamespace = null)
    {
        var type = FindType(ownerName, xmlNamespace);
        if (type is null)
        {
            return [];
        }

        var result = new List<IndexedXamlProperty>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = type;
        var depth = 0;

        while (current is not null && depth < 12)
        {
            foreach (var prop in current.AttachedProperties)
            {
                if (seen.Add(prop.Name))
                {
                    result.Add(prop);
                }
            }

            current = !string.IsNullOrEmpty(current.BaseTypeFullName) && current.BaseTypeFullName != "System.Object"
                ? FindType(current.BaseTypeFullName)
                : null;
            depth++;
        }

        return result;
    }

    public IReadOnlyList<string> GetEnumValues(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return [];
        }

        var clean = typeName.TrimEnd('?');
        if (_typesByFullName.TryGetValue(clean, out var byFull))
        {
            var e = byFull.FirstOrDefault(t => t.IsEnum);
            if (e is not null)
            {
                return e.EnumValues;
            }
        }

        var dot = clean.LastIndexOf('.');
        var shortName = dot >= 0 ? clean[(dot + 1)..] : clean;
        return _enumsByShortName.TryGetValue(shortName, out var enumType)
            ? enumType.EnumValues
            : [];
    }

    private IReadOnlyList<string> ResolveClrNamespaces(string xmlNamespace)
    {
        if (xmlNamespace.StartsWith("clr-namespace:", StringComparison.OrdinalIgnoreCase))
        {
            var rest = xmlNamespace["clr-namespace:".Length..];
            var semi = rest.IndexOf(';');
            var clrNs = (semi >= 0 ? rest[..semi] : rest).Trim();
            return string.IsNullOrEmpty(clrNs) ? [] : [clrNs];
        }

        if (xmlNamespace.StartsWith("using:", StringComparison.OrdinalIgnoreCase))
        {
            var clrNs = xmlNamespace["using:".Length..].Trim();
            return string.IsNullOrEmpty(clrNs) ? [] : [clrNs];
        }

        if (_xmlToClrNamespaces.TryGetValue(xmlNamespace, out var mapped))
        {
            return mapped.ToList();
        }

        return [];
    }

    private void IndexAssembly(string dllPath)
    {
        try
        {
            using var stream = File.OpenRead(dllPath);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                return;
            }

            var reader = peReader.GetMetadataReader();
            var assemblyName = reader.IsAssembly
                ? reader.GetString(reader.GetAssemblyDefinition().Name)
                : Path.GetFileNameWithoutExtension(dllPath);

            // 1. Read [XmlnsDefinition(xmlNamespace, clrNamespace)] custom attributes
            foreach (var attrHandle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                TryReadXmlnsDefinition(reader, attrHandle);
            }

            // 2. Read public top-level types
            var typeProvider = new SimpleTypeNameProvider();
            foreach (var typeHandle in reader.TypeDefinitions)
            {
                var typeDef = reader.GetTypeDefinition(typeHandle);
                var attrs = typeDef.Attributes;
                if ((attrs & TypeAttributes.VisibilityMask) != TypeAttributes.Public)
                {
                    continue;
                }

                var rawName = reader.GetString(typeDef.Name);
                if (rawName.StartsWith('<'))
                {
                    continue; // compiler-generated
                }

                // Strip generic arity for display (e.g. ItemsControl`1 -> ItemsControl)
                var tick = rawName.IndexOf('`');
                if (tick >= 0)
                {
                    continue; // generic definitions aren't directly instantiated as XAML tags
                }

                var ns = reader.GetString(typeDef.Namespace);
                var fullName = string.IsNullOrEmpty(ns) ? rawName : $"{ns}.{rawName}";
                var (baseFull, baseShort) = ResolveBaseTypeName(reader, typeDef.BaseType);
                var isEnum = baseFull == "System.Enum";
                var isAbstract = (attrs & TypeAttributes.Abstract) != 0;

                var enumValues = new List<string>();
                var properties = new List<IndexedXamlProperty>();
                var attachedProps = new List<IndexedXamlProperty>();

                if (isEnum)
                {
                    foreach (var fieldHandle in typeDef.GetFields())
                    {
                        var field = reader.GetFieldDefinition(fieldHandle);
                        if ((field.Attributes & FieldAttributes.Literal) != 0 &&
                            (field.Attributes & FieldAttributes.Public) != 0)
                        {
                            enumValues.Add(reader.GetString(field.Name));
                        }
                    }
                }
                else
                {
                    var getterNames = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var propHandle in typeDef.GetProperties())
                    {
                        var prop = reader.GetPropertyDefinition(propHandle);
                        var propName = reader.GetString(prop.Name);
                        var accessors = prop.GetAccessors();
                        if (accessors.Getter.IsNil)
                        {
                            continue;
                        }

                        var getter = reader.GetMethodDefinition(accessors.Getter);
                        if ((getter.Attributes & MethodAttributes.Public) == 0 ||
                            (getter.Attributes & MethodAttributes.Static) != 0)
                        {
                            continue;
                        }

                        string propType;
                        try
                        {
                            var sig = prop.DecodeSignature(typeProvider, genericContext: null);
                            propType = sig.ReturnType;
                        }
                        catch
                        {
                            propType = "object";
                        }

                        var doc = GetXmlSummary($"P:{fullName}.{propName}");
                        if (getterNames.Add(propName))
                        {
                            properties.Add(new IndexedXamlProperty(propName, propType, fullName, doc));
                        }
                    }

                    // Discover attached properties from static public Get<Name> / Set<Name> methods
                    var setMethods = new HashSet<string>(StringComparer.Ordinal);
                    var getMethods = new List<(string Name, MethodDefinition Def)>();
                    foreach (var methodHandle in typeDef.GetMethods())
                    {
                        var method = reader.GetMethodDefinition(methodHandle);
                        if ((method.Attributes & MethodAttributes.Public) == 0 ||
                            (method.Attributes & MethodAttributes.Static) == 0)
                        {
                            continue;
                        }

                        var mName = reader.GetString(method.Name);
                        if (mName.StartsWith("Set", StringComparison.Ordinal) && mName.Length > 3)
                        {
                            setMethods.Add(mName[3..]);
                        }
                        else if (mName.StartsWith("Get", StringComparison.Ordinal) && mName.Length > 3)
                        {
                            getMethods.Add((mName[3..], method));
                        }
                    }

                    foreach (var (apName, getMethod) in getMethods)
                    {
                        if (!setMethods.Contains(apName))
                        {
                            continue;
                        }

                        string apType;
                        try
                        {
                            var sig = getMethod.DecodeSignature(typeProvider, genericContext: null);
                            if (sig.ParameterTypes.Length != 1)
                            {
                                continue;
                            }

                            apType = sig.ReturnType;
                        }
                        catch
                        {
                            apType = "object";
                        }

                        var doc = GetXmlSummary($"M:{fullName}.Get{apName}") ?? GetXmlSummary($"F:{fullName}.{apName}Property");
                        attachedProps.Add(new IndexedXamlProperty(apName, apType, fullName, doc, IsAttached: true));
                    }
                }

                var summary = GetXmlSummary($"T:{fullName}");
                var indexed = new IndexedXamlType(
                    rawName,
                    ns,
                    fullName,
                    baseFull,
                    baseShort,
                    assemblyName,
                    isEnum,
                    isAbstract,
                    properties,
                    attachedProps,
                    enumValues,
                    summary);

                AddToBucket(_typesByFullName, fullName, indexed);
                AddToBucket(_typesByShortName, rawName, indexed);
                if (!string.IsNullOrEmpty(ns))
                {
                    AddToBucket(_typesByClrNamespace, ns, indexed);
                }

                if (isEnum)
                {
                    _enumsByShortName.TryAdd(rawName, indexed);
                }
            }
        }
        catch
        {
            // Ignore unreadable or non-managed binaries.
        }
    }

    private void TryReadXmlnsDefinition(MetadataReader reader, CustomAttributeHandle attrHandle)
    {
        try
        {
            var attr = reader.GetCustomAttribute(attrHandle);
            var attrTypeName = GetAttributeTypeName(reader, attr.Constructor);
            if (attrTypeName is null ||
                !attrTypeName.EndsWith("XmlnsDefinitionAttribute", StringComparison.Ordinal))
            {
                return;
            }

            var valueReader = reader.GetBlobReader(attr.Value);
            if (valueReader.Length < 4 || valueReader.ReadUInt16() != 0x0001)
            {
                return;
            }

            var xmlNs = valueReader.ReadSerializedString();
            var clrNs = valueReader.ReadSerializedString();
            if (!string.IsNullOrWhiteSpace(xmlNs) && !string.IsNullOrWhiteSpace(clrNs))
            {
                if (!_xmlToClrNamespaces.TryGetValue(xmlNs, out var set))
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    _xmlToClrNamespaces[xmlNs] = set;
                }

                set.Add(clrNs);
            }
        }
        catch
        {
            // Ignore malformed custom attribute blobs.
        }
    }

    private static string? GetAttributeTypeName(MetadataReader reader, EntityHandle constructor)
    {
        if (constructor.Kind == HandleKind.MemberReference)
        {
            var mr = reader.GetMemberReference((MemberReferenceHandle)constructor);
            if (mr.Parent.Kind == HandleKind.TypeReference)
            {
                var tr = reader.GetTypeReference((TypeReferenceHandle)mr.Parent);
                return reader.GetString(tr.Name);
            }
            if (mr.Parent.Kind == HandleKind.TypeDefinition)
            {
                var td = reader.GetTypeDefinition((TypeDefinitionHandle)mr.Parent);
                return reader.GetString(td.Name);
            }
        }
        else if (constructor.Kind == HandleKind.MethodDefinition)
        {
            var md = reader.GetMethodDefinition((MethodDefinitionHandle)constructor);
            var td = reader.GetTypeDefinition(md.GetDeclaringType());
            return reader.GetString(td.Name);
        }

        return null;
    }

    private static (string? FullName, string? ShortName) ResolveBaseTypeName(MetadataReader reader, EntityHandle baseHandle)
    {
        if (baseHandle.IsNil)
        {
            return (null, null);
        }

        if (baseHandle.Kind == HandleKind.TypeReference)
        {
            var tr = reader.GetTypeReference((TypeReferenceHandle)baseHandle);
            var ns = reader.GetString(tr.Namespace);
            var name = reader.GetString(tr.Name);
            return (string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}", name);
        }

        if (baseHandle.Kind == HandleKind.TypeDefinition)
        {
            var td = reader.GetTypeDefinition((TypeDefinitionHandle)baseHandle);
            var ns = reader.GetString(td.Namespace);
            var name = reader.GetString(td.Name);
            return (string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}", name);
        }

        return (null, null);
    }

    private void LoadXmlDocsForAssembly(string dllPath)
    {
        var xmlPath = Path.ChangeExtension(dllPath, ".xml");
        if (!File.Exists(xmlPath))
        {
            return;
        }

        try
        {
            var xdoc = XDocument.Load(xmlPath);
            var members = xdoc.Root?.Element("members")?.Elements("member");
            if (members is null)
            {
                return;
            }

            foreach (var member in members)
            {
                var name = member.Attribute("name")?.Value;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var summary = member.Element("summary")?.Value;
                if (string.IsNullOrWhiteSpace(summary))
                {
                    continue;
                }

                var normalized = string.Join(' ', summary.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (!string.IsNullOrEmpty(normalized))
                {
                    _xmlDocs.TryAdd(name, normalized);
                }
            }
        }
        catch
        {
            // Ignore malformed XML doc files.
        }
    }

    private string? GetXmlSummary(string memberId) =>
        _xmlDocs.TryGetValue(memberId, out var summary) ? summary : null;

    private static void AddToBucket(Dictionary<string, List<IndexedXamlType>> dict, string key, IndexedXamlType type)
    {
        if (!dict.TryGetValue(key, out var list))
        {
            list = [];
            dict[key] = list;
        }

        list.Add(type);
    }

    private static string? FindProjectDirectory(string? startDir)
    {
        var dir = startDir;
        var depth = 0;
        while (!string.IsNullOrEmpty(dir) && depth < 8)
        {
            if (File.Exists(Path.Combine(dir, "obj", "project.assets.json")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir);
            depth++;
        }

        return null;
    }

    public static IReadOnlyList<string> DiscoverAssembliesFromAssets(string assetsPath)
    {
        var results = new List<string>();
        var packageFolders = new List<string>();

        using var stream = File.OpenRead(assetsPath);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        if (root.TryGetProperty("packageFolders", out var pfElem) && pfElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in pfElem.EnumerateObject())
            {
                packageFolders.Add(prop.Name);
            }
        }

        if (packageFolders.Count == 0 ||
            !root.TryGetProperty("targets", out var targetsElem) ||
            targetsElem.ValueKind != JsonValueKind.Object)
        {
            return results;
        }

        var libPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("libraries", out var libsElem) && libsElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var lib in libsElem.EnumerateObject())
            {
                if (lib.Value.TryGetProperty("path", out var pathProp) && pathProp.GetString() is { } relPath)
                {
                    libPaths[lib.Name] = relPath;
                }
            }
        }

        foreach (var target in targetsElem.EnumerateObject())
        {
            if (target.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var pkg in target.Value.EnumerateObject())
            {
                if (!libPaths.TryGetValue(pkg.Name, out var relPkgPath))
                {
                    continue;
                }

                // Prefer compile assemblies (contain XML doc siblings and public API surface), fallback to runtime
                var section = pkg.Value.TryGetProperty("compile", out var compileElem) && compileElem.ValueKind == JsonValueKind.Object
                    ? compileElem
                    : pkg.Value.TryGetProperty("runtime", out var runtimeElem) && runtimeElem.ValueKind == JsonValueKind.Object
                        ? runtimeElem
                        : default;

                if (section.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (var asset in section.EnumerateObject())
                {
                    if (!asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var normalizedAsset = asset.Name.Replace('/', Path.DirectorySeparatorChar);
                    foreach (var folder in packageFolders)
                    {
                        var fullPath = Path.Combine(folder, relPkgPath.Replace('/', Path.DirectorySeparatorChar), normalizedAsset);
                        if (File.Exists(fullPath))
                        {
                            results.Add(fullPath);
                            break;
                        }
                    }
                }
            }

            // First matching target is enough for XAML metadata discovery
            if (results.Count > 0)
            {
                break;
            }
        }

        return results;
    }

    private sealed class SimpleTypeNameProvider : ISignatureTypeProvider<string, object?>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
        {
            PrimitiveTypeCode.Boolean => "bool",
            PrimitiveTypeCode.Byte => "byte",
            PrimitiveTypeCode.SByte => "sbyte",
            PrimitiveTypeCode.Char => "char",
            PrimitiveTypeCode.Int16 => "short",
            PrimitiveTypeCode.UInt16 => "ushort",
            PrimitiveTypeCode.Int32 => "int",
            PrimitiveTypeCode.UInt32 => "uint",
            PrimitiveTypeCode.Int64 => "long",
            PrimitiveTypeCode.UInt64 => "ulong",
            PrimitiveTypeCode.Single => "float",
            PrimitiveTypeCode.Double => "double",
            PrimitiveTypeCode.String => "string",
            PrimitiveTypeCode.Object => "object",
            PrimitiveTypeCode.Void => "void",
            _ => typeCode.ToString()
        };

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            reader.GetString(reader.GetTypeDefinition(handle).Name);

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
            reader.GetString(reader.GetTypeReference(handle).Name);

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            "object";

        public string GetArrayType(string elementType, ArrayShape shape) => $"{elementType}[]";
        public string GetByReferenceType(string elementType) => elementType;
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments)
        {
            var tick = genericType.IndexOf('`');
            var name = tick >= 0 ? genericType[..tick] : genericType;
            return name == "Nullable" && typeArguments.Length == 1
                ? $"{typeArguments[0]}?"
                : $"{name}<{string.Join(", ", typeArguments)}>";
        }

        public string GetGenericMethodParameter(object? genericContext, int index) => $"T{index}";
        public string GetGenericTypeParameter(object? genericContext, int index) => $"T{index}";
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => $"{elementType}*";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "delegate*";
        public string GetSZArrayType(string elementType) => $"{elementType}[]";
    }
}
