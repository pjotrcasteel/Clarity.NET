using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Clarity;

internal static class SourceReview
{
    internal static void Analyze(string? before, string? after, FileReview file)
    {
        var oldDecl = Parse(before, file.Change.OldPath, file.Warnings);
        var newDecl = Parse(after, file.Change.NewPath, file.Warnings);
        if (oldDecl is null || newDecl is null) return;

        var oldGroups = oldDecl.ToLookup(d => d.Key, StringComparer.Ordinal);
        var newGroups = newDecl.ToLookup(d => d.Key, StringComparer.Ordinal);
        foreach (string key in oldGroups.Select(g => g.Key).Union(newGroups.Select(g => g.Key), StringComparer.Ordinal))
        {
            var olds = oldGroups[key].ToArray();
            var news = newGroups[key].ToArray();
            if (olds.Length > 1 || news.Length > 1)
            {
                file.Warnings.Add($"Ambiguous declaration identity {key}; inspect the diff.");
                continue;
            }

            var previous = olds.SingleOrDefault();
            var current = news.SingleOrDefault();
            if (previous?.Content == current?.Content && previous?.Exposure == current?.Exposure) continue;
            var evidence = new Evidence(previous, current, file.Change.OldPath, file.Change.NewPath);
            file.Evidence.Add(evidence);
            if (evidence.ExposureUncertain)
                file.Warnings.Add($"External accessibility uncertain: {evidence.Name} [{evidence.Locations}].");
        }

        // Correlation is a hint, never a rewrite of the observed additions/removals.
        // Match only unique method families on both sides, within this file.
        foreach (var removed in file.Evidence.Where(e => e.Previous?.Family is not null && e.Current is null))
        {
            var family = removed.Previous!.Family;
            if (oldDecl.Count(d => d.Family == family) != 1 || newDecl.Count(d => d.Family == family) != 1) continue;
            var added = file.Evidence.SingleOrDefault(e => e.Previous is null && e.Current?.Family == family);
            if (added is not null)
                file.Correlations.Add(new(removed, added));
        }
    }

    static List<Declaration>? Parse(string? source, string path, List<string> warnings)
    {
        if (source is null) return [];
        var root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14)).GetCompilationUnitRoot();
        var errors = root.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count != 0)
        {
            warnings.Add($"{path}:{errors[0].Location.GetLineSpan().StartLinePosition.Line + 1}: {errors[0].GetMessage()}");
            return null;
        }
        if (root.DescendantTrivia(descendIntoTrivia: true).Any(t => t.IsDirective))
        {
            warnings.Add($"Directives in {path}; parsed with default symbols, inspect conditional/configuration-dependent code.");
        }
        if (root.Members.OfType<GlobalStatementSyntax>().Any())
        {
            warnings.Add($"Top-level statements in {path} are not analysed.");
        }

        var declarations = new List<Declaration>();
        foreach (var import in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            string text = string.Join(" ", import.DescendantTokens().Select(t => t.Text));
            declarations.Add(new("import:" + Owner(import) + ":" + text, "import " + text,
                Fingerprint(import.DescendantTokens()), null, text, Exposure.NotApplicable, null, null, import.GetLocation().GetLineSpan().StartLinePosition.Line + 1, import.SpanStart));
        }
        foreach (var node in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            switch (node)
            {
                case BaseTypeDeclarationSyntax type:
                    Add(type, "type:" + TypeName(type), TypeName(type), TypeHeader(type), TypeHeader(type), null);
                    break;
                case DelegateDeclarationSyntax d:
                    Add(d, "delegate:" + Owner(d) + "." + d.Identifier.ValueText + Arity(d.TypeParameterList),
                        Owner(d) + "." + d.Identifier.ValueText, d.DescendantTokens(), d.DescendantTokens(), null);
                    break;
                case BaseMethodDeclarationSyntax method:
                    string name = MethodName(method);
                    Add(method, "method:" + Owner(method) + "." + name, Owner(method) + "." + name,
                        method.DescendantTokens(), WithoutBodies(method), Complexity(method),
                        Owner(method) + "." + MethodFamily(method));
                    break;
                case PropertyDeclarationSyntax p:
                    Add(p, "property:" + Owner(p) + "." + p.Identifier.ValueText + p.ExplicitInterfaceSpecifier,
                        Owner(p) + "." + p.Identifier.ValueText, p.DescendantTokens(), WithoutBodies(p), null);
                    break;
                case IndexerDeclarationSyntax ix:
                    string indexer = Owner(ix) + "." + ix.ExplicitInterfaceSpecifier + "this" + Parameters(ix.ParameterList.Parameters);
                    Add(ix, "indexer:" + indexer, indexer, ix.DescendantTokens(), WithoutBodies(ix), null);
                    break;
                case EventDeclarationSyntax ev:
                    Add(ev, "event:" + Owner(ev) + "." + ev.Identifier.ValueText + ev.ExplicitInterfaceSpecifier,
                        Owner(ev) + "." + ev.Identifier.ValueText, ev.DescendantTokens(), WithoutBodies(ev), null);
                    break;
                case BaseFieldDeclarationSyntax field:
                    IEnumerable<SyntaxToken> fieldHeader = field.Modifiers;
                    if (field is EventFieldDeclarationSyntax eventField)
                        fieldHeader = fieldHeader.Append(eventField.EventKeyword);
                    fieldHeader = fieldHeader.Concat(field.Declaration.Type.DescendantTokens());
                    foreach (var variable in field.Declaration.Variables)
                    {
                        var signature = fieldHeader.Concat(variable.DescendantTokens());
                        var content = field.AttributeLists.SelectMany(a => a.DescendantTokens()).Concat(signature);
                        var fieldContract = field.Modifiers.Any(SyntaxKind.ConstKeyword) ? content :
                            field.AttributeLists.SelectMany(a => a.DescendantTokens()).Concat(fieldHeader).Append(variable.Identifier);
                        Add(field, "field:" + Owner(field) + "." + variable.Identifier.ValueText,
                            Owner(field) + "." + variable.Identifier.ValueText, content, fieldContract, null);
                    }
                    break;
                case EnumMemberDeclarationSyntax em:
                    Add(em, "enum:" + Owner(em) + "." + em.Identifier.ValueText,
                        Owner(em) + "." + em.Identifier.ValueText, em.DescendantTokens(), em.DescendantTokens(), null);
                    break;
            }
        }
        return declarations;

        void Add(MemberDeclarationSyntax node, string key, string name, IEnumerable<SyntaxToken> content, IEnumerable<SyntaxToken> signature, int? complexity, string? family = null)
        {
            var signatureTokens = signature.ToArray();
            declarations.Add(new(key, name, Fingerprint(content), Fingerprint(signatureTokens),
                string.Join(" ", signatureTokens.Select(t => t.Text)), EffectiveExposure(node),
                complexity, family, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, node.SpanStart));
        }
    }

    static string Fingerprint(IEnumerable<SyntaxToken> tokens) => string.Concat(tokens.Select(t => $"{t.RawKind}:{t.Text.Length}:{t.Text};"));
    static string Arity(TypeParameterListSyntax? list) => list is null ? "" : $"<{list.Parameters.Count}>";
    static string TypeSegment(BaseTypeDeclarationSyntax type) => type.Identifier.ValueText + (type is TypeDeclarationSyntax t ? Arity(t.TypeParameterList) : "");
    static string Owner(SyntaxNode node) => string.Join(".", node.Ancestors().Reverse().Select(a => a switch
    {
        BaseNamespaceDeclarationSyntax ns => string.Concat(ns.Name.DescendantTokens().Select(t => t.ValueText)),
        BaseTypeDeclarationSyntax type => TypeSegment(type),
        _ => null
    }).OfType<string>());
    static string TypeName(BaseTypeDeclarationSyntax type) => string.Join(".", new[] { Owner(type), TypeSegment(type) }.Where(s => s.Length > 0));
    static string Parameters(SeparatedSyntaxList<ParameterSyntax> parameters) => "(" + string.Join(", ", parameters.Select(p =>
        string.Concat(p.Modifiers.Select(t => t.ValueText + " ")) + string.Concat(p.Type?.DescendantTokens().Select(t => t.ValueText) ?? []))) + ")";
    static string MethodName(BaseMethodDeclarationSyntax method) => MethodFamily(method) + Parameters(method.ParameterList.Parameters);
    static string MethodFamily(BaseMethodDeclarationSyntax method) => method switch
    {
        MethodDeclarationSyntax m => m.ExplicitInterfaceSpecifier?.ToString() + m.Identifier.ValueText + Arity(m.TypeParameterList),
        ConstructorDeclarationSyntax c => c.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static " + c.Identifier.ValueText : c.Identifier.ValueText,
        DestructorDeclarationSyntax d => "~" + d.Identifier.ValueText,
        OperatorDeclarationSyntax op => "operator " + op.OperatorToken.ValueText,
        ConversionOperatorDeclarationSyntax conv => conv.ImplicitOrExplicitKeyword.ValueText + " operator " + conv.Type.WithoutTrivia(),
        _ => method.Kind().ToString()
    };

    static IEnumerable<SyntaxToken> TypeHeader(BaseTypeDeclarationSyntax type) =>
        type.DescendantTokens().Where(t => type.OpenBraceToken.RawKind == 0 || t.SpanStart < type.OpenBraceToken.SpanStart);

    static IEnumerable<SyntaxToken> WithoutBodies(MemberDeclarationSyntax member) => member.DescendantTokens().Where(t =>
        !t.Parent!.AncestorsAndSelf().TakeWhile(n => n != member).Any(n => n is BlockSyntax or ArrowExpressionClauseSyntax or ConstructorInitializerSyntax ||
            n is EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax }) &&
        !t.IsKind(SyntaxKind.SemicolonToken));

    // Source-level effective public visibility; inheritance and compilation are not resolved.
    static Exposure EffectiveExposure(MemberDeclarationSyntax node)
    {
        var exposure = DeclaredExposure(node);
        foreach (var containing in node.Ancestors().OfType<BaseTypeDeclarationSyntax>())
        {
            var outer = DeclaredExposure(containing);
            if (outer == Exposure.Hidden) return Exposure.Hidden;
            if (outer == Exposure.Unknown && exposure == Exposure.Public) exposure = Exposure.Unknown;
        }
        return exposure;
    }

    static Exposure DeclaredExposure(MemberDeclarationSyntax node)
    {
        var modifiers = node.Modifiers;
        if (node is ConstructorDeclarationSyntax && modifiers.Any(SyntaxKind.StaticKeyword))
            return Exposure.Hidden;
        if (modifiers.Any(SyntaxKind.PrivateKeyword) || modifiers.Any(SyntaxKind.FileKeyword))
            return Exposure.Hidden;
        if (modifiers.Any(SyntaxKind.ProtectedKeyword))
            return Exposure.Unknown; // External derivability is not established by syntax.
        if (modifiers.Any(SyntaxKind.InternalKeyword)) return Exposure.Hidden;
        if (modifiers.Any(SyntaxKind.PublicKeyword)) return Exposure.Public;
        if (node.Parent is InterfaceDeclarationSyntax && node is MethodDeclarationSyntax { ExplicitInterfaceSpecifier: not null }
            or PropertyDeclarationSyntax { ExplicitInterfaceSpecifier: not null }
            or IndexerDeclarationSyntax { ExplicitInterfaceSpecifier: not null }
            or EventDeclarationSyntax { ExplicitInterfaceSpecifier: not null })
            return Exposure.Unknown;
        if (node is EnumMemberDeclarationSyntax || node.Parent is InterfaceDeclarationSyntax)
            return Exposure.Public;
        if (modifiers.Any(SyntaxKind.PartialKeyword))
            return Exposure.Unknown; // An omitted access modifier may be supplied by another part.
        return Exposure.Hidden;
    }

    static int Complexity(BaseMethodDeclarationSyntax method)
    {
        if (method.Body is null && method.ExpressionBody is null) return 0;
        return 1 + method.DescendantNodes().Count(n => n.Kind() is
            SyntaxKind.IfStatement or SyntaxKind.ForStatement or SyntaxKind.ForEachStatement or SyntaxKind.ForEachVariableStatement or
            SyntaxKind.WhileStatement or SyntaxKind.DoStatement or SyntaxKind.CaseSwitchLabel or SyntaxKind.CasePatternSwitchLabel or
            SyntaxKind.SwitchExpressionArm or SyntaxKind.CatchClause or SyntaxKind.ConditionalExpression or
            SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression);
    }
}
