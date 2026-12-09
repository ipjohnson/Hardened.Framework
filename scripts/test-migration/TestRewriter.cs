using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

static class Migration
{
    public static string Name(AttributeSyntax attribute)
    {
        var name = attribute.Name switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.Text,
            AliasQualifiedNameSyntax a => a.Name.Identifier.Text,
            SimpleNameSyntax s => s.Identifier.Text,
            _ => attribute.Name.ToString(),
        };
        return name.EndsWith("Attribute", StringComparison.Ordinal)
            ? name[..^"Attribute".Length]
            : name;
    }
}

sealed class TestRewriter(ProjectIndex index) : CSharpSyntaxRewriter
{
    static readonly HashSet<string> XunitTestAttributes = ["Fact", "Theory", "ModuleTest"];

    static readonly HashSet<string> XunitAssemblyAttributes =
    [
        "AssemblyFixture",
        "CaptureConsole",
        "CaptureTrace",
        "CollectionBehavior",
        "TestCaseOrderer",
        "TestCollectionOrderer",
        "TestFramework",
        "TestPipelineStartup",
    ];

    public bool HasMockParameter { get; private set; }

    // Each at its line in the file as it was read.
    public List<(int Line, string Message)> Findings { get; } = [];

    void Report(SyntaxNode node, string message) =>
        Findings.Add((node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, message));

    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        var attributes = node.AttributeLists.SelectMany(l => l.Attributes).ToList();
        var isTest = attributes.Any(a =>
            XunitTestAttributes.Contains(Migration.Name(a)) || Migration.Name(a) == "VerifyTest"
        );
        var usesToken =
            isTest
            && node.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Any(IsCurrentToken);
        var tokenParameter = node.ParameterList.Parameters.FirstOrDefault(p =>
            p.Type?.ToString() == "CancellationToken"
        );

        if (isTest && node.ParameterList.Parameters.Count == 0)
        {
            var moduleTest = attributes.FirstOrDefault(a => Migration.Name(a) == "ModuleTest");
            if (moduleTest is not null && moduleTest.ArgumentList is null)
            {
                Report(
                    node,
                    $"[ModuleTest] {node.Identifier.Text} takes no parameter, so VerificationGlue builds no container and no startup attribute runs"
                );
            }
        }

        // From the original node: a rewritten one has no ancestors and no line in the file.
        var attributeLists = RewriteAttributeLists(node.AttributeLists);
        var visited = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
        visited = visited.WithAttributeLists(attributeLists);

        if (usesToken)
        {
            var name = tokenParameter?.Identifier.Text ?? "cancellationToken";
            visited = (MethodDeclarationSyntax)new TokenReplacer(name).Visit(visited)!;
            if (tokenParameter is null)
            {
                var parameter = Parameter(Identifier("cancellationToken"))
                    .WithType(ParseTypeName("CancellationToken "));
                var parameters =
                    visited.ParameterList.Parameters.Count == 0
                        ? SingletonSeparatedList(parameter)
                        : visited.ParameterList.Parameters.Add(parameter);
                visited = visited.WithParameterList(
                    visited.ParameterList.WithParameters(parameters)
                );
            }
        }
        return RewriteTheoryData(
            node,
            visited,
            visited.ReturnType,
            visited.ExpressionBody?.Expression,
            t => visited.WithReturnType(t)
        );
    }

    public override SyntaxNode? VisitPropertyDeclaration(PropertyDeclarationSyntax node)
    {
        var visited = (PropertyDeclarationSyntax)base.VisitPropertyDeclaration(node)!;
        var body = visited.ExpressionBody?.Expression ?? visited.Initializer?.Value;
        return RewriteTheoryData(node, visited, visited.Type, body, t => visited.WithType(t));
    }

    // TheoryData<A, B> built by a collection initializer becomes IEnumerable<(A, B)> built from tuples.
    SyntaxNode RewriteTheoryData(
        SyntaxNode original,
        SyntaxNode member,
        TypeSyntax type,
        ExpressionSyntax? body,
        Func<TypeSyntax, SyntaxNode> withType
    )
    {
        if (type is not GenericNameSyntax { Identifier.Text: "TheoryData" } generic)
        {
            return member;
        }
        var initializer = body switch
        {
            ImplicitObjectCreationExpressionSyntax
            {
                ArgumentList.Arguments.Count: 0,
                Initializer: { } i
            } => i,
            ObjectCreationExpressionSyntax
            {
                Type: GenericNameSyntax { Identifier.Text: "TheoryData" },
                Initializer: { } i
            } => i,
            _ => null,
        };
        if (initializer is null)
        {
            Report(
                original,
                "TheoryData not built by a collection initializer: a [RowSource] member returns tuples"
            );
            return member;
        }
        var arguments = generic.TypeArgumentList.Arguments;
        var element =
            arguments.Count == 1 ? arguments[0].ToString() : $"({string.Join(", ", arguments)})";
        var items = initializer.Expressions.Select(e =>
            e
                is InitializerExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.ComplexElementInitializerExpression
                } tuple
                ? (ExpressionSyntax)
                    TupleExpression(
                            SeparatedList(
                                tuple.Expressions.Select(x => Argument(x.WithoutTrivia())),
                                tuple
                                    .Expressions.GetSeparators()
                                    .Select(s => s.WithoutTrivia().WithTrailingTrivia(Space))
                            )
                        )
                        .WithTriviaFrom(e)
                : e
        );
        var list = initializer.WithExpressions(
            SeparatedList(items, initializer.Expressions.GetSeparators())
        );
        var creation = ((ObjectCreationExpressionSyntax)ParseExpression($"new List<{element}>() "))
            .WithInitializer(list)
            .WithTriviaFrom(body!);
        var rebuilt = withType(ParseTypeName($"IEnumerable<{element}>").WithTriviaFrom(type));
        return rebuilt switch
        {
            MethodDeclarationSyntax m => m.WithExpressionBody(
                m.ExpressionBody!.WithExpression(creation)
            ),
            PropertyDeclarationSyntax p when p.ExpressionBody is not null => p.WithExpressionBody(
                p.ExpressionBody.WithExpression(creation)
            ),
            PropertyDeclarationSyntax p => p.WithInitializer(p.Initializer!.WithValue(creation)),
            _ => rebuilt,
        };
    }

    public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
    {
        var attributeLists = RewriteAttributeLists(node.AttributeLists);
        var visited = (ClassDeclarationSyntax)base.VisitClassDeclaration(node)!;
        visited = visited.WithAttributeLists(attributeLists);

        if (visited.BaseList is { } baseList)
        {
            var types = new List<BaseTypeSyntax>();
            var changed = false;
            foreach (var type in baseList.Types)
            {
                var name = type.Type.ToString();
                var simple = type.Type is GenericNameSyntax g
                    ? g.Identifier.Text
                    : name.Split('.').Last();
                if (
                    simple.EndsWith("Tests", StringComparison.Ordinal)
                    && !index.Classes.Contains(simple)
                )
                {
                    Report(
                        node,
                        $"{name}: inherits tests from another assembly, which VerificationGlue does not discover"
                    );
                }
                if (name is "IAsyncLifetime" or "Xunit.IAsyncLifetime")
                {
                    types.Add(
                        SimpleBaseType(ParseTypeName("IAsyncInitializer"))
                            .WithLeadingTrivia(type.GetLeadingTrivia())
                    );
                    types.Add(
                        SimpleBaseType(ParseTypeName("IAsyncDisposable"))
                            .WithTrailingTrivia(type.GetTrailingTrivia())
                    );
                    changed = true;
                    continue;
                }
                if (
                    name.StartsWith("IClassFixture<", StringComparison.Ordinal)
                    || name.StartsWith("ICollectionFixture<", StringComparison.Ordinal)
                )
                {
                    Report(
                        node,
                        $"{name}: becomes [Container<T>] with class scope, or a [Shared] service"
                    );
                }
                types.Add(type);
            }
            if (changed)
            {
                var comma = Token(SyntaxKind.CommaToken).WithTrailingTrivia(Space);
                visited = visited.WithBaseList(
                    baseList.WithTypes(
                        SeparatedList(types, Enumerable.Repeat(comma, types.Count - 1))
                    )
                );
            }
        }
        return visited;
    }

    public override SyntaxNode? VisitAttributeList(AttributeListSyntax node)
    {
        if (node.Target?.Identifier.Text is "assembly" or "module")
        {
            foreach (
                var attribute in node.Attributes.Where(a =>
                    XunitAssemblyAttributes.Contains(Migration.Name(a))
                )
            )
            {
                Report(
                    attribute,
                    $"[{node.Target.Identifier.Text}: {attribute}]: an xUnit assembly attribute this tool does not map"
                );
            }
        }
        return base.VisitAttributeList(node);
    }

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
    {
        if (IsCurrentToken(node))
        {
            // Outside a test method. Hardened.Requests.Testing brings Xunit.TestContext, so the name
            // is qualified, and VerificationGlue's TestContext.Current is null outside a test.
            return ParseExpression("VerificationGlue.Tests.TestContext.Current!.CancellationToken")
                .WithTriviaFrom(node);
        }
        if (node.Expression.ToString() == "TestContext.Current")
        {
            Report(node, $"{node}: an xUnit TestContext member this tool does not map");
        }
        return base.VisitMemberAccessExpression(node);
    }

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        if (
            node.Expression is MemberAccessExpressionSyntax
            {
                Expression: IdentifierNameSyntax { Identifier.Text: "Assert" }
            } access
        )
        {
            var replacement = access.Name.Identifier.Text switch
            {
                "Skip" => "Skip.Test",
                "SkipWhen" => "Skip.When",
                "SkipUnless" => "Skip.Unless",
                _ => null,
            };
            if (replacement is not null)
            {
                var visited = (InvocationExpressionSyntax)base.VisitInvocationExpression(node)!;
                return visited.WithExpression(
                    ParseExpression(replacement).WithTriviaFrom(visited.Expression)
                );
            }
        }
        return base.VisitInvocationExpression(node);
    }

    public override SyntaxNode? VisitUsingDirective(UsingDirectiveSyntax node)
    {
        var name = node.Name?.ToString() ?? "";
        if (name == "DependencyModules.xUnit.Attributes")
        {
            var needed = node.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)
                ? index.NameModuleTest.Count > 0
                : index.NameModuleTest.Contains(node.SyntaxTree.FilePath);
            if (
                !needed
                && node.GetLeadingTrivia()
                    .All(t =>
                        t.IsKind(SyntaxKind.WhitespaceTrivia)
                        || t.IsKind(SyntaxKind.EndOfLineTrivia)
                    )
            )
            {
                return null;
            }
            Report(
                node,
                $"using {name}: DependencyModules.xUnit4 is no longer referenced, and ModuleTestAttribute is still named outside an attribute"
            );
            return node;
        }
        if (name.StartsWith("DependencyModules.xUnit.", StringComparison.Ordinal))
        {
            Report(node, $"using {name}: DependencyModules.xUnit4 is no longer referenced");
        }
        if (
            (name.StartsWith("Xunit.", StringComparison.Ordinal) && name != "Xunit.Assert")
            || name == "SimpleFixture.xUnit"
        )
        {
            Report(node, $"using {name}: an xUnit extensibility namespace");
        }
        return base.VisitUsingDirective(node);
    }

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
    {
        if (node.Identifier.Text is "ITestOutputHelper" or "TheoryDataRow" or "ITestCaseInfo")
        {
            Report(node, $"{node.Identifier.Text}: see the VerificationGlue migration table");
        }
        return base.VisitIdentifierName(node);
    }

    public override SyntaxNode? VisitParameter(ParameterSyntax node)
    {
        if (node.AttributeLists.SelectMany(l => l.Attributes).Any(a => Migration.Name(a) == "Mock"))
        {
            HasMockParameter = true;
        }
        return base.VisitParameter(node);
    }

    static bool IsCurrentToken(MemberAccessExpressionSyntax node) =>
        node.Name.Identifier.Text == "CancellationToken"
        && node.Expression.ToString()
            is "TestContext.Current"
                or "TestContext.Current!"
                or "Xunit.TestContext.Current"
                or "VerificationGlue.Tests.TestContext.Current!";

    SyntaxList<AttributeListSyntax> RewriteAttributeLists(SyntaxList<AttributeListSyntax> lists)
    {
        var result = new List<AttributeListSyntax>();
        foreach (var list in lists)
        {
            var kept = new List<AttributeSyntax>();
            var added = new List<AttributeSyntax>();
            foreach (var attribute in list.Attributes)
            {
                kept.Add(RewriteAttribute(attribute, added));
            }
            result.Add(list.WithAttributes(SeparatedList(kept, list.Attributes.GetSeparators())));
            foreach (var extra in added)
            {
                var indent = list.GetLeadingTrivia()
                    .LastOrDefault(t => t.IsKind(SyntaxKind.WhitespaceTrivia));
                result.Add(
                    AttributeList(SingletonSeparatedList(extra))
                        .WithLeadingTrivia(indent)
                        .WithTrailingTrivia(list.GetTrailingTrivia())
                );
            }
        }
        return List(result);
    }

    AttributeSyntax RewriteAttribute(AttributeSyntax attribute, List<AttributeSyntax> added)
    {
        var name = Migration.Name(attribute);
        var arguments = attribute.ArgumentList?.Arguments ?? default;
        switch (name)
        {
            case "Fact" or "Theory" or "ModuleTest":
                foreach (var argument in arguments)
                {
                    switch (argument.NameEquals?.Name.Identifier.Text)
                    {
                        case "Skip":
                            added.Add(Attr($"Skip({argument.Expression})"));
                            break;
                        case "Explicit" when argument.Expression.ToString() == "true":
                            added.Add(Attr("Explicit"));
                            break;
                        case "Timeout":
                            added.Add(Attr($"TimeLimit({argument.Expression})"));
                            break;
                        case null when argument.Expression is TypeOfExpressionSyntax typeOf:
                            added.Add(Attr($"Container<{typeOf.Type}>"));
                            break;
                        default:
                            Report(
                                attribute,
                                $"[{name}] argument {argument}: no mapping in this tool"
                            );
                            break;
                    }
                }
                return Attr("VerifyTest").WithTriviaFrom(attribute);
            case "InlineData":
            {
                ReportHiddenTypes(attribute);
                var mapped = arguments.Select(a =>
                    a.NameEquals?.Name.Identifier.Text == "TestDisplayName"
                        ? a.WithNameEquals(
                            a.NameEquals.WithName(
                                IdentifierName("DisplayName").WithTriviaFrom(a.NameEquals.Name)
                            )
                        )
                        : a
                );
                return attribute
                    .WithName(IdentifierName("Row").WithTriviaFrom(attribute.Name))
                    .WithArgumentList(
                        (attribute.ArgumentList ?? AttributeArgumentList()).WithArguments(
                            SeparatedList(mapped, arguments.GetSeparators())
                        )
                    );
            }
            case "Row":
                ReportHiddenTypes(attribute);
                return attribute;
            case "MemberData":
                // A row of values that are not primitives needs a key or deterministic replay. A
                // static member gives the same rows each time it is read, so it replays.
                return Attr($"RowSource({arguments}, DeterministicReplay = true)")
                    .WithTriviaFrom(attribute);
            case "AutoData" or "InlineAutoData" or "MemberAutoData":
                Report(
                    attribute,
                    $"[{name}]: SimpleFixture's xUnit data attribute has no VerificationGlue counterpart; construct the values in the test"
                );
                return attribute;
            case "ClassData":
                Report(attribute, $"{attribute}: becomes an ITestDataSource");
                return attribute;
            case "Collection":
            {
                var key = arguments.FirstOrDefault()?.Expression;
                var exclusive = key is not null && index.IsExclusiveCollection(key);
                return Attr(
                        $"ScheduleGroup({key?.ToString() ?? "\"\""}, MaxParallel = 1{(exclusive ? ", Exclusive = true" : "")})"
                    )
                    .WithTriviaFrom(attribute);
            }
            case "CollectionDefinition":
                Report(attribute, $"{attribute}: the class can go once nothing references it");
                return attribute;
            case "NSubstituteSupport":
                Report(
                    attribute,
                    "[NSubstituteSupport]: does not create a [Mock] parameter's mock on VerificationGlue"
                );
                return attribute;
            default:
                return attribute;
        }
    }

    // The generated registration names a row's typeof outside the test class, so a type it cannot
    // see fails the build as VGT0002.
    void ReportHiddenTypes(AttributeSyntax attribute)
    {
        if (attribute.ArgumentList is null)
        {
            return;
        }
        foreach (
            var typeOf in attribute.ArgumentList.DescendantNodes().OfType<TypeOfExpressionSyntax>()
        )
        {
            if (
                typeOf
                    .Type.DescendantNodesAndSelf()
                    .OfType<SimpleNameSyntax>()
                    .Any(n => index.IsHiddenType(n, attribute))
            )
            {
                Report(
                    typeOf,
                    $"{typeOf}: names a private, protected or file-local type, which the generated registration cannot see (VGT0002); make it internal"
                );
            }
        }
    }

    static AttributeSyntax Attr(string text) =>
        (
            (AttributeListSyntax)
                ParseCompilationUnit($"[{text}] class C {{}}").Members[0].AttributeLists[0]
        ).Attributes[0];

    sealed class TokenReplacer(string name) : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitMemberAccessExpression(
            MemberAccessExpressionSyntax node
        ) =>
            IsCurrentToken(node)
                ? IdentifierName(name).WithTriviaFrom(node)
                : base.VisitMemberAccessExpression(node);
    }
}
