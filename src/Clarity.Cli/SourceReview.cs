using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Clarity;

internal static class SourceReview
{
    record Declaration(string Key, string Name, string Content, string? Contract, string? ContractText, int? Complexity, int Line);

    internal static bool Report(string? before, string? after, string oldPath, string newPath)
    {
        var oldDecl = Parse(before, oldPath, out bool oldComplete);
        var newDecl = Parse(after, newPath, out bool newComplete);
        if (oldDecl is null || newDecl is null) return false;

        bool complete = oldComplete && newComplete;
        int changes = 0;
        var oldGroups = oldDecl.ToLookup(d => d.Key, StringComparer.Ordinal);
        var newGroups = newDecl.ToLookup(d => d.Key, StringComparer.Ordinal);
        foreach (string key in oldGroups.Select(g => g.Key).Union(newGroups.Select(g => g.Key), StringComparer.Ordinal))
        {
            var olds = oldGroups[key].ToArray();
            var news = newGroups[key].ToArray();
            if (olds.Length > 1 || news.Length > 1)
            {
                Console.WriteLine($"  INCOMPLETE: ambiguous declaration identity {Program.Display(key)}; inspect the diff.");
                complete = false;
                continue;
            }

            var previous = olds.SingleOrDefault();
            var current = news.SingleOrDefault();
            if (previous?.Content == current?.Content) continue;
            changes++;
            string action = previous is null ? "Added" : current is null ? "Removed" : "Changed";
            string locations = previous is null ? Location(newPath, current!) : current is null ? Location(oldPath, previous) :
                $"{Location(oldPath, previous)} -> {Location(newPath, current)}";
            Console.WriteLine($"  {action}: {Program.Display((current ?? previous)!.Name)} [{locations}]");
            if (previous?.Contract != current?.Contract)
            {
                string kind = previous?.Contract is null ? "added" : current?.Contract is null ? "removed" : "changed";
                Console.WriteLine($"    Declared public/protected surface {kind}");
                if (previous?.ContractText is not null)
                    Console.WriteLine($"      - {Program.Display(previous.ContractText)}");
                if (current?.ContractText is not null)
                    Console.WriteLine($"      + {Program.Display(current.ContractText)}");
            }

            if (previous?.Complexity is not null || current?.Complexity is not null)
            {
                int oldValue = previous?.Complexity ?? 0, newValue = current?.Complexity ?? 0;
                Console.WriteLine($"    Method complexity proxy: {oldValue} -> {newValue} ({newValue - oldValue:+0;-0;0})");
            }
        }

        if (changes == 0) Console.WriteLine("  No tracked declaration token changes; other source differences may still matter.");
        return complete;
    }

    static string Location(string path, Declaration declaration) => $"{Program.Display(path)}:{declaration.Line}";

    static List<Declaration>? Parse(string? source, string path, out bool complete)
    {
        complete = true;
        if (source is null) return [];
        var root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14)).GetCompilationUnitRoot();
        var errors = root.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count != 0)
        {
            Console.WriteLine($"  INCOMPLETE: {Program.Display(path)}:{errors[0].Location.GetLineSpan().StartLinePosition.Line + 1}: {Program.Display(errors[0].GetMessage())}");
            complete = false;
            return null;
        }
        if (root.DescendantTrivia(descendIntoTrivia: true).Any(t => t.IsDirective))
        {
            Console.WriteLine($"  INCOMPLETE: directives in {Program.Display(path)}; parsed with default symbols, inspect conditional/configuration-dependent code.");
            complete = false;
        }
        if (root.Members.OfType<GlobalStatementSyntax>().Any())
        {
            Console.WriteLine($"  INCOMPLETE: top-level statements in {Program.Display(path)} are not analysed.");
            complete = false;
        }

        var declarations = new List<Declaration>();
        foreach (var import in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            string text = string.Join(" ", import.DescendantTokens().Select(t => t.Text));
            declarations.Add(new("import:" + Owner(import) + ":" + text, "import " + text,
                Fingerprint(import.DescendantTokens()), null, null, null, import.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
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
                        method.DescendantTokens(), WithoutBodies(method), Complexity(method));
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

        void Add(MemberDeclarationSyntax node, string key, string name, IEnumerable<SyntaxToken> content, IEnumerable<SyntaxToken> signature, int? complexity)
        {
            var declared = IsDeclaredSurface(node);
            var signatureTokens = signature.ToArray();
            declarations.Add(new(key, name, Fingerprint(content), declared ? Fingerprint(signatureTokens) : null,
                declared ? string.Join(" ", signatureTokens.Select(t => t.Text)) : null,
                complexity, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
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
    static string MethodName(BaseMethodDeclarationSyntax method) => (method switch
    {
        MethodDeclarationSyntax m => m.ExplicitInterfaceSpecifier?.ToString() + m.Identifier.ValueText + Arity(m.TypeParameterList),
        ConstructorDeclarationSyntax c => c.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static " + c.Identifier.ValueText : c.Identifier.ValueText,
        DestructorDeclarationSyntax d => "~" + d.Identifier.ValueText,
        OperatorDeclarationSyntax op => "operator " + op.OperatorToken.ValueText,
        ConversionOperatorDeclarationSyntax conv => conv.ImplicitOrExplicitKeyword.ValueText + " operator " + conv.Type.WithoutTrivia(),
        _ => method.Kind().ToString()
    }) + Parameters(method.ParameterList.Parameters);

    static IEnumerable<SyntaxToken> TypeHeader(BaseTypeDeclarationSyntax type) =>
        type.DescendantTokens().Where(t => type.OpenBraceToken.RawKind == 0 || t.SpanStart < type.OpenBraceToken.SpanStart);

    static IEnumerable<SyntaxToken> WithoutBodies(MemberDeclarationSyntax member) => member.DescendantTokens().Where(t =>
        !t.Parent!.AncestorsAndSelf().TakeWhile(n => n != member).Any(n => n is BlockSyntax or ArrowExpressionClauseSyntax or ConstructorInitializerSyntax ||
            n is EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax }) &&
        !t.IsKind(SyntaxKind.SemicolonToken));

    static bool IsDeclaredSurface(MemberDeclarationSyntax node)
    {
        var modifiers = node.Modifiers;
        return modifiers.Any(SyntaxKind.PublicKeyword) || modifiers.Any(SyntaxKind.ProtectedKeyword) ||
            (node.Parent is InterfaceDeclarationSyntax &&
                !modifiers.Any(SyntaxKind.PrivateKeyword) && !modifiers.Any(SyntaxKind.InternalKeyword)) ||
            node is EnumMemberDeclarationSyntax;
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
