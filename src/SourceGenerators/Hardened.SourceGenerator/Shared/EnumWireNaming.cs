using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Hardened.SourceGenerator.Shared;

/// <summary>
/// The wire vocabulary of a code-first enum, resolved once and used everywhere it shows.
/// </summary>
/// <remarks>
/// <para>
/// Four places have to agree about what an enum's values are: the JSON converter that writes them,
/// the converter that reads them back, the string converter a path or query parameter binds
/// through, and the <c>enum</c> array in the generated OpenAPI document. Any two of those
/// disagreeing is a defect no build reports - the last pairing is the one that shipped, with the
/// document declaring <c>"type":"string"</c> for enums the serializer wrote as integers.
/// </para>
/// <para>
/// So the policy is resolved here and the callers ask rather than deciding. It is not a formatting
/// helper; it is the single definition of a contract.
/// </para>
/// </remarks>
internal static class EnumWireNaming
{
    private const string AttributeName = "JsonEnumNamingAttribute";
    private const string AttributeNamespace = "Hardened.Requests.Abstract.Attributes";

    /// <summary>
    /// What an application that has said nothing gets.
    /// </summary>
    /// <remarks>
    /// CamelCase, to match the property names an enum value sits beside - a camelCase document
    /// carrying a PascalCase value reads as an oversight, because it was one.
    /// </remarks>
    public const string DefaultNaming = "CamelCase";

    /// <summary>
    /// The naming an enum goes on the wire under, or null when Hardened gives it no vocabulary.
    /// </summary>
    /// <param name="application">
    /// The assembly being compiled. Its <c>[assembly: JsonEnumNaming]</c> names every enum whose
    /// own assembly declared nothing, wherever that enum is declared.
    /// </param>
    /// <remarks>
    /// <para>
    /// The enum's own attribute, else the default its declaring assembly declared, else the
    /// application's, else <see cref="DefaultNaming"/>. A shared library that declares a default
    /// keeps that vocabulary in every application that serves its types. One that declares none
    /// is written the way the application writes its own enums.
    /// </para>
    /// <para>
    /// Null leaves the enum to System.Text.Json, which writes the underlying number. The document
    /// publishes that number rather than a vocabulary the wire does not carry.
    /// </para>
    /// </remarks>
    public static string? NamingFor(INamedTypeSymbol enumType, IAssemblySymbol? application)
    {
        if (!HasVocabulary(enumType, application))
        {
            return null;
        }

        return Declared(enumType)
            ?? Declared(enumType.ContainingAssembly)
            ?? (application == null ? null : Declared(application))
            ?? DefaultNaming;
    }

    /// <summary>
    /// The naming declared directly on a symbol, or null when it carries no attribute.
    /// </summary>
    public static string? Declared(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            var attributeClass = attribute.AttributeClass;

            if (
                attributeClass?.Name != AttributeName
                || attributeClass.ContainingNamespace?.ToDisplayString() != AttributeNamespace
            )
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length == 0)
            {
                continue;
            }

            var value = attribute.ConstructorArguments[0].Value;

            // The argument is the enum's underlying int. Its member name is the naming's name,
            // which is what every consumer here switches on.
            if (value is int ordinal)
            {
                return NameOf(ordinal);
            }
        }

        return null;
    }

    private static string? NameOf(int ordinal) =>
        ordinal switch
        {
            0 => "MemberName",
            1 => "CamelCase",
            2 => "KebabCaseLower",
            3 => "SnakeCaseLower",
            4 => "SnakeCaseUpper",
            _ => null,
        };

    /// <summary>
    /// The wire value for one member, under a resolved naming.
    /// </summary>
    public static string Value(string memberName, string naming) =>
        naming switch
        {
            "CamelCase" => CamelCase(memberName),
            "KebabCaseLower" => Delimited(memberName, '-', upper: false),
            "SnakeCaseLower" => Delimited(memberName, '_', upper: false),
            "SnakeCaseUpper" => Delimited(memberName, '_', upper: true),
            _ => memberName,
        };

    /// <summary>
    /// Whether Hardened gives this enum a vocabulary at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every enum a served or bound type reaches, whichever assembly declares it. A model library
    /// is where shared enums live, and leaving its enums out wrote them as numbers under a document
    /// that published strings.
    /// </para>
    /// <para>
    /// Three kinds are left to System.Text.Json. An enum the .NET platform declares: a model graph
    /// reaches further than it looks - a property typed <c>Exception</c> pulls in
    /// <c>System.Reflection.MethodImplAttributes</c>, which is combined like flags without saying
    /// so - and its vocabulary is not the application's to redefine. <c>[Flags]</c>, whoever
    /// declares it: a flags value is a combination of members rather than one of them, so there is
    /// no member name to write and no single value to read back. And an enum generated code in the
    /// application cannot name, because the converter has to.
    /// </para>
    /// </remarks>
    public static bool HasVocabulary(INamedTypeSymbol enumType, IAssemblySymbol? application)
    {
        if (HasFlags(enumType))
        {
            return false;
        }

        var assembly = enumType.ContainingAssembly;

        if (assembly == null)
        {
            return false;
        }

        if (SymbolEqualityComparer.Default.Equals(assembly, application))
        {
            return true;
        }

        return !IsPlatform(assembly) && IsVisibleTo(enumType, application);
    }

    /// <summary>
    /// Whether an assembly is part of the .NET platform rather than an application or a library.
    /// </summary>
    /// <remarks>
    /// By name, which is how the platform is laid out: the runtime is <c>System.*</c> with
    /// <c>mscorlib</c> and <c>netstandard</c> as facades, and ASP.NET Core and the extensions are
    /// <c>Microsoft.*</c>.
    /// </remarks>
    private static bool IsPlatform(IAssemblySymbol assembly)
    {
        var name = assembly.Name;

        return name is "mscorlib" or "netstandard" or "System"
            || name.StartsWith("System.", System.StringComparison.Ordinal)
            || name.StartsWith("Microsoft.", System.StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether code compiled into <paramref name="application"/> can name the enum.
    /// </summary>
    private static bool IsVisibleTo(INamedTypeSymbol enumType, IAssemblySymbol? application)
    {
        for (INamedTypeSymbol? type = enumType; type != null; type = type.ContainingType)
        {
            switch (type.DeclaredAccessibility)
            {
                case Accessibility.Public:
                    continue;
                case Accessibility.Internal
                or Accessibility.ProtectedOrInternal
                    when application != null && type.ContainingAssembly.GivesAccessTo(application):
                    continue;
                default:
                    return false;
            }
        }

        return true;
    }

    private static bool HasFlags(INamedTypeSymbol enumType) =>
        enumType
            .GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass?.Name == "FlagsAttribute"
                && attribute.AttributeClass.ContainingNamespace?.ToDisplayString() == "System"
            );

    /// <summary>
    /// Every distinct member of an enum, paired with the value it goes out as.
    /// </summary>
    /// <remarks>
    /// Distinct by underlying value and by wire value, because neither is guaranteed unique and a
    /// duplicate is not a warning. Two members sharing a value - <c>PrivateScope</c> and
    /// <c>ReuseSlot</c> are both 0 - give two switch arms on one constant, which is CS8510 and does
    /// not compile; two members naming the same wire value give the same on the read side. The first
    /// declared wins, which is the same one <c>Enum.ToString</c> picks.
    /// </remarks>
    public static IReadOnlyList<(string Member, string Wire)> Members(
        INamedTypeSymbol enumType,
        string naming
    )
    {
        var members = new List<(string Member, string Wire)>();
        var seenValues = new HashSet<object>();
        var seenWire = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var field in enumType.GetMembers().OfType<IFieldSymbol>())
        {
            if (!field.IsConst || field.ConstantValue == null)
            {
                continue;
            }

            if (!seenValues.Add(field.ConstantValue))
            {
                continue;
            }

            var wire = Value(field.Name, naming);

            if (!seenWire.Add(wire))
            {
                continue;
            }

            members.Add((field.Name, wire));
        }

        return members;
    }

    private static string CamelCase(string name)
    {
        if (name.Length == 0 || !char.IsUpper(name[0]))
        {
            return name;
        }

        // An acronym run keeps going until the last capital before a lower-case letter, so IOStream
        // becomes ioStream rather than iOStream. A name that is all capitals lowercases entirely.
        var prefix = 1;

        while (prefix < name.Length && char.IsUpper(name[prefix]))
        {
            prefix++;
        }

        // Only when a run of capitals actually ran on into a word. Without the first test a
        // single leading capital steps back to zero and nothing is lowered at all, so CamelCase
        // returned its input for every ordinary name - Standard, Low, Open - which is nearly all
        // of them.
        if (prefix > 1 && prefix < name.Length)
        {
            prefix--;
        }

        return name.Substring(0, prefix).ToLowerInvariant() + name.Substring(prefix);
    }

    /// <summary>
    /// Word boundaries become <paramref name="separator"/>.
    /// </summary>
    /// <remarks>
    /// A boundary is a capital following a lower-case letter or a digit, or the last capital of a
    /// run that is followed by a lower-case letter - so <c>InProgress</c> is two words,
    /// <c>HTTPProxy</c> is <c>http-proxy</c> rather than <c>h-t-t-p-proxy</c>, and <c>Plus1</c>
    /// stays one word.
    /// </remarks>
    private static string Delimited(string name, char separator, bool upper)
    {
        var builder = new StringBuilder(name.Length + 4);

        for (var index = 0; index < name.Length; index++)
        {
            var current = name[index];

            if (index > 0 && char.IsUpper(current))
            {
                var previous = name[index - 1];
                var startsWord = !char.IsUpper(previous);
                var endsAcronym =
                    char.IsUpper(previous)
                    && index + 1 < name.Length
                    && char.IsLower(name[index + 1]);

                if (startsWord || endsAcronym)
                {
                    builder.Append(separator);
                }
            }

            builder.Append(upper ? char.ToUpperInvariant(current) : char.ToLowerInvariant(current));
        }

        return builder.ToString();
    }
}
