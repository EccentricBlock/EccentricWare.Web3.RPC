// Public API index. See docs/tools/README.md for usage.
//
// Reads the library sources with Roslyn (syntax trees only, no compilation), lists every public type and member with
// its file and line, cross-checks the result against PublicAPI.Shipped/Unshipped.txt, and writes
// docs/tools/public-api-index.tsv. If a Markdown file with the generated-section markers exists at docs/start-here.md
// (optional; the repository no longer ships one), it also regenerates those sections from the same facts plus the
// hand-written descriptions in api-descriptions.txt.

using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ApiIndex;

internal static class Program
{
    private const string RootNamespace = "EccentricWare.Web3.RPC";
    private const string LibraryDir = "src/EccentricWare.Web3.RPC";
    private const string IndexFile = "docs/tools/public-api-index.tsv";
    private const string DescriptionsFile = "docs/tools/api-descriptions.txt";
    private const string StartHereFile = "docs/start-here.md";

    private static int Main(string[] args)
    {
        bool check = args.Contains("--check");
        bool strict = args.Contains("--strict");
        string? repo = ArgValue(args, "--repo") ?? FindRepoRoot(Directory.GetCurrentDirectory());
        if (repo is null)
        {
            Console.Error.WriteLine("Cannot find the repository root (EccentricWare.Web3.RPC.slnx). Pass --repo <path>.");
            return 2;
        }

        var model = SourceModel.Load(repo, LibraryDir);
        var api = PublicApiFile.Load(Path.Combine(repo, LibraryDir));
        var descriptions = Descriptions.Load(Path.Combine(repo, DescriptionsFile));

        bool ok = CrossCheck(model, api, args.Contains("--verbose"));
        ok &= descriptions.Validate(model);

        string tsv = IndexWriter.WriteTsv(model, api);
        string startHerePath = Path.Combine(repo, StartHereFile);
        bool hasStartHere = File.Exists(startHerePath);
        string startHere = hasStartHere ? File.ReadAllText(startHerePath) : "";
        // Always render, so description fallbacks are reported even when there is no Markdown file to update.
        string newStartHere = MarkdownWriter.Apply(hasStartHere ? startHere : MarkdownWriter.MarkerTemplate, model, api, descriptions);
        ok &= descriptions.ReportFallbacks(strict);
        if (ArgValue(args, "--draft") is { } draftPath)
        {
            // Stubs for api-descriptions.txt: each key with its full XML summary, ready to shorten by hand.
            File.WriteAllLines(draftPath, descriptions.Fallbacks.SelectMany(f => new[] { "# " + f.Summary, f.Key + " => " + Docs.FirstSentence(f.Summary) }));
            Console.WriteLine($"Wrote {descriptions.Fallbacks.Count} description stubs to {draftPath}.");
        }

        if (check)
        {
            ok &= Compare(Path.Combine(repo, IndexFile), tsv);
            if (hasStartHere)
            {
                ok &= Compare(startHerePath, newStartHere, startHere);
            }
        }
        else
        {
            File.WriteAllText(Path.Combine(repo, IndexFile), tsv);
            if (hasStartHere && newStartHere != startHere)
            {
                File.WriteAllText(startHerePath, newStartHere);
            }

            Console.WriteLine(hasStartHere
                ? $"Wrote {IndexFile} and the generated sections of {StartHereFile}."
                : $"Wrote {IndexFile}. {StartHereFile} does not exist, so no Markdown sections were generated.");
        }

        return ok ? 0 : 1;
    }

    private static bool Compare(string path, string expected, string? actual = null)
    {
        actual ??= File.Exists(path) ? File.ReadAllText(path) : "";
        if (actual == expected)
        {
            return true;
        }

        Console.Error.WriteLine($"STALE: {path} differs from the sources. Re-run without --check.");
        return false;
    }

    private static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string? FindRepoRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EccentricWare.Web3.RPC.slnx")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    /// <summary>Every PublicAPI entry must map to a declaration or to a member the compiler synthesises.</summary>
    private static bool CrossCheck(SourceModel model, PublicApiFile api, bool verbose)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in model.PublicTypes)
        {
            declared.Add(t.FullName);
            foreach (var m in t.Members)
            {
                declared.Add(m.ApiKey);
            }
        }

        int matchedDeclared = 0, matchedImplicit = 0;
        var missing = new List<string>();
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in api.Entries)
        {
            if (declared.Contains(entry.Key))
            {
                matchedDeclared++;
                usedKeys.Add(entry.Key);
            }
            else if (model.IsImplicitMember(entry))
            {
                matchedImplicit++;
                if (verbose)
                {
                    Console.WriteLine($"    IMPLICIT {entry.Raw}");
                }
            }
            else
            {
                missing.Add(entry.Raw);
            }
        }

        var unlisted = declared.Where(k => !usedKeys.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();

        Console.WriteLine($"PublicAPI entries: {api.Entries.Count} (from {string.Join(", ", api.Files)})");
        Console.WriteLine($"  matched to a source declaration: {matchedDeclared}");
        Console.WriteLine($"  matched to a compiler-generated member: {matchedImplicit}");
        Console.WriteLine($"  missing from the index: {missing.Count}");
        foreach (var m in missing)
        {
            Console.WriteLine($"    MISSING {m}");
        }

        Console.WriteLine($"Index items not in PublicAPI files: {unlisted.Count}");
        foreach (var k in unlisted)
        {
            Console.WriteLine($"    EXTRA {k}");
        }

        return missing.Count == 0 && unlisted.Count == 0;
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// Source model
// ---------------------------------------------------------------------------------------------------------------------

internal sealed record TypeEntry(
    string Namespace,
    string Name,
    string Kind,
    string File,
    int Line,
    string Summary,
    bool IsPublic,
    TypeDeclKind DeclKind,
    bool IsRecord,
    bool IsStatic,
    bool IsPositional,
    bool HasInstanceCtor)
{
    public List<MemberEntry> Members { get; } = [];

    public string FullName => Namespace.Length == 0 ? Name : $"{Namespace}.{Name}";

    /// <summary>Description key: the full name relative to the root namespace.</summary>
    public string Key => Relative(FullName);

    public static string Relative(string fullName) =>
        fullName.StartsWith("EccentricWare.Web3.RPC.", StringComparison.Ordinal) ? fullName["EccentricWare.Web3.RPC.".Length..] : fullName;
}

internal enum TypeDeclKind { Class, Struct, Interface, Enum, Delegate }

internal sealed record MemberEntry(
    string Kind,
    string Signature,
    string Key,
    string ApiKey,
    string Name,
    string File,
    int Line,
    string Summary);

internal sealed class SourceModel
{
    public List<TypeEntry> AllTypes { get; } = [];

    public IEnumerable<TypeEntry> PublicTypes => AllTypes.Where(t => t.IsPublic);

    public static SourceModel Load(string repo, string libraryDir)
    {
        var model = new SourceModel();
        string root = Path.Combine(repo, libraryDir);
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(repo, f).Replace('\\', '/'))
            .Where(f => !f.Contains("/bin/") && !f.Contains("/obj/"))
            .OrderBy(f => f, StringComparer.Ordinal);

        // Partial types are merged under their first declaration that carries a summary (else the first one).
        var byName = new Dictionary<string, TypeEntry>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(repo, file)), path: file);
            foreach (var decl in tree.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>()
                         .Where(d => d is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax))
            {
                var entry = CreateType(decl, file);
                if (byName.TryGetValue(entry.FullName, out var existing))
                {
                    if (existing.Summary.Length == 0 && entry.Summary.Length > 0)
                    {
                        var merged = entry with { };
                        merged.Members.AddRange(existing.Members);
                        model.AllTypes[model.AllTypes.IndexOf(existing)] = merged;
                        byName[entry.FullName] = merged;
                        existing = merged;
                    }

                    AddMembers(existing, decl, file);
                }
                else
                {
                    byName[entry.FullName] = entry;
                    model.AllTypes.Add(entry);
                    AddMembers(entry, decl, file);
                }
            }
        }

        foreach (var t in model.AllTypes)
        {
            t.Members.Sort((a, b) => a.File == b.File ? a.Line.CompareTo(b.Line) : string.CompareOrdinal(a.File, b.File));
        }

        return model;
    }

    private static TypeEntry CreateType(MemberDeclarationSyntax decl, string file)
    {
        string ns = string.Join(".", decl.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()));
        var containers = decl.Ancestors().OfType<BaseTypeDeclarationSyntax>().Reverse().Select(TypeName).ToList();
        string name = string.Join(".", containers.Append(TypeName(decl)));
        bool isPublic = IsTypeVisible(decl) && decl.Ancestors().OfType<BaseTypeDeclarationSyntax>().All(IsTypeVisible);
        var mods = decl.Modifiers;
        bool isStatic = mods.Any(SyntaxKind.StaticKeyword);
        var token = Identifier(decl);
        string summary = Docs.Summary(decl);

        return decl switch
        {
            RecordDeclarationSyntax r => new TypeEntry(ns, name, Kind(r), file, Line(token), summary, isPublic,
                r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? TypeDeclKind.Struct : TypeDeclKind.Class,
                IsRecord: true, isStatic, IsPositional: r.ParameterList is not null, HasInstanceCtor: HasCtor(r)),
            ClassDeclarationSyntax c => new TypeEntry(ns, name, Kind(c), file, Line(token), summary, isPublic,
                TypeDeclKind.Class, false, isStatic, c.ParameterList is not null, HasCtor(c)),
            StructDeclarationSyntax s => new TypeEntry(ns, name, Kind(s), file, Line(token), summary, isPublic,
                TypeDeclKind.Struct, false, isStatic, s.ParameterList is not null, HasCtor(s)),
            InterfaceDeclarationSyntax i => new TypeEntry(ns, name, "interface", file, Line(token), summary, isPublic,
                TypeDeclKind.Interface, false, false, false, false),
            EnumDeclarationSyntax e => new TypeEntry(ns, name, HasAttribute(e.AttributeLists, "Flags") ? "enum (flags)" : "enum",
                file, Line(token), summary, isPublic, TypeDeclKind.Enum, false, false, false, false),
            DelegateDeclarationSyntax d => new TypeEntry(ns, name, "delegate", file, Line(token), summary, isPublic,
                TypeDeclKind.Delegate, false, false, false, false),
            _ => throw new InvalidOperationException(decl.Kind().ToString()),
        };
    }

    private static bool HasCtor(TypeDeclarationSyntax t) =>
        t.ParameterList is not null ||
        t.Members.OfType<ConstructorDeclarationSyntax>().Any(c => !c.Modifiers.Any(SyntaxKind.StaticKeyword));

    private static string Kind(TypeDeclarationSyntax t)
    {
        var words = t.Modifiers
            .Where(m => m.Kind() is SyntaxKind.StaticKeyword or SyntaxKind.SealedKeyword or SyntaxKind.AbstractKeyword
                or SyntaxKind.ReadOnlyKeyword or SyntaxKind.RefKeyword)
            .Select(m => m.Text).ToList();
        words.Add(t switch
        {
            RecordDeclarationSyntax r when r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) => "record struct",
            RecordDeclarationSyntax => "record",
            StructDeclarationSyntax => "struct",
            _ => "class",
        });
        return string.Join(" ", words);
    }

    private static void AddMembers(TypeEntry type, MemberDeclarationSyntax decl, string file)
    {
        string full = type.FullName;
        string simple = type.Name.Split('.').Last();
        bool isInterface = type.DeclKind == TypeDeclKind.Interface;

        if (decl is EnumDeclarationSyntax e)
        {
            foreach (var m in e.Members)
            {
                string value = m.EqualsValue is null ? "" : " = " + Text.Clean(m.EqualsValue.Value);
                type.Members.Add(new MemberEntry("enum member", m.Identifier.Text + value, $"{type.Key}.{m.Identifier.Text}",
                    $"{full}|{m.Identifier.Text}", m.Identifier.Text, file, Line(m.Identifier), Docs.Summary(m)));
            }

            return;
        }

        if (decl is not TypeDeclarationSyntax td)
        {
            return;
        }

        // Primary constructor and, for records, the positional properties it declares.
        if (td.ParameterList is not null && (decl is RecordDeclarationSyntax || td.Modifiers.Any(SyntaxKind.PublicKeyword)))
        {
            var ps = td.ParameterList.Parameters;
            type.Members.Add(new MemberEntry("constructor", $"{simple}{Text.Params(td.ParameterList)}",
                $"{type.Key}.{simple}({Text.ParamTypes(td.ParameterList)})", $"{full}|{simple}|{Text.ParamNames(td.ParameterList)}",
                simple, file, Line(td.Identifier), "Primary constructor."));
            if (decl is RecordDeclarationSyntax rec)
            {
                bool mutable = rec.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) && !rec.Modifiers.Any(SyntaxKind.ReadOnlyKeyword);
                foreach (var p in ps)
                {
                    // A positional parameter only yields a property when no member of that name exists already.
                    if (td.Members.Any(m => MemberName(m) == p.Identifier.Text))
                    {
                        continue;
                    }

                    type.Members.Add(new MemberEntry("property",
                        $"{Text.Clean(p.Type!)} {p.Identifier.Text} {{ get; {(mutable ? "set;" : "init;")} }}",
                        $"{type.Key}.{p.Identifier.Text}", $"{full}|{p.Identifier.Text}", p.Identifier.Text, file,
                        Line(p.Identifier), Docs.Param(decl, p.Identifier.Text)));
                }
            }
        }

        foreach (var m in td.Members)
        {
            if (m is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax || !IsMemberVisible(m, type, isInterface))
            {
                continue;
            }

            string summary = Docs.Summary(m);
            string mods = Text.Modifiers(m.Modifiers, isInterface);
            switch (m)
            {
                case MethodDeclarationSyntax md when md.ExplicitInterfaceSpecifier is null:
                    type.Members.Add(new MemberEntry("method",
                        $"{mods}{Text.Clean(md.ReturnType)} {md.Identifier.Text}{md.TypeParameterList?.ToString() ?? ""}{Text.Params(md.ParameterList)}",
                        $"{type.Key}.{md.Identifier.Text}({Text.ParamTypes(md.ParameterList)})",
                        $"{full}|{md.Identifier.Text}|{Text.ParamNames(md.ParameterList)}", md.Identifier.Text, file, Line(md.Identifier), summary));
                    break;
                case ConstructorDeclarationSyntax cd when !cd.Modifiers.Any(SyntaxKind.StaticKeyword):
                    type.Members.Add(new MemberEntry("constructor", $"{simple}{Text.Params(cd.ParameterList)}",
                        $"{type.Key}.{simple}({Text.ParamTypes(cd.ParameterList)})",
                        $"{full}|{simple}|{Text.ParamNames(cd.ParameterList)}", simple, file, Line(cd.Identifier), summary));
                    break;
                case PropertyDeclarationSyntax pd when pd.ExplicitInterfaceSpecifier is null:
                    type.Members.Add(new MemberEntry("property",
                        $"{mods}{Text.Clean(pd.Type)} {pd.Identifier.Text} {Text.Accessors(pd.AccessorList, pd.ExpressionBody)}",
                        $"{type.Key}.{pd.Identifier.Text}", $"{full}|{pd.Identifier.Text}", pd.Identifier.Text, file, Line(pd.Identifier), summary));
                    break;
                case IndexerDeclarationSyntax ix when ix.ExplicitInterfaceSpecifier is null:
                    type.Members.Add(new MemberEntry("indexer",
                        $"{mods}{Text.Clean(ix.Type)} this{Text.Params(ix.ParameterList)} {Text.Accessors(ix.AccessorList, ix.ExpressionBody)}",
                        $"{type.Key}.this[{Text.ParamTypes(ix.ParameterList)}]", $"{full}|this|{Text.ParamNames(ix.ParameterList)}",
                        "this", file, Line(ix.ThisKeyword), summary));
                    break;
                case FieldDeclarationSyntax fd:
                    foreach (var v in fd.Declaration.Variables)
                    {
                        string init = fd.Modifiers.Any(SyntaxKind.ConstKeyword) && v.Initializer is not null ? " = " + Text.Clean(v.Initializer.Value) : "";
                        type.Members.Add(new MemberEntry("field", $"{mods}{Text.Clean(fd.Declaration.Type)} {v.Identifier.Text}{init}",
                            $"{type.Key}.{v.Identifier.Text}", $"{full}|{v.Identifier.Text}", v.Identifier.Text, file, Line(v.Identifier), summary));
                    }

                    break;
                case EventFieldDeclarationSyntax ef:
                    foreach (var v in ef.Declaration.Variables)
                    {
                        type.Members.Add(new MemberEntry("event", $"{mods}event {Text.Clean(ef.Declaration.Type)} {v.Identifier.Text}",
                            $"{type.Key}.{v.Identifier.Text}", $"{full}|{v.Identifier.Text}", v.Identifier.Text, file, Line(v.Identifier), summary));
                    }

                    break;
                case EventDeclarationSyntax ev when ev.ExplicitInterfaceSpecifier is null:
                    type.Members.Add(new MemberEntry("event", $"{mods}event {Text.Clean(ev.Type)} {ev.Identifier.Text}",
                        $"{type.Key}.{ev.Identifier.Text}", $"{full}|{ev.Identifier.Text}", ev.Identifier.Text, file, Line(ev.Identifier), summary));
                    break;
                case OperatorDeclarationSyntax op:
                    type.Members.Add(new MemberEntry("operator",
                        $"{mods}{Text.Clean(op.ReturnType)} operator {op.OperatorToken.Text}{Text.Params(op.ParameterList)}",
                        $"{type.Key}.operator {op.OperatorToken.Text}({Text.ParamTypes(op.ParameterList)})",
                        $"{full}|operator {op.OperatorToken.Text}|{Text.ParamNames(op.ParameterList)}", "operator " + op.OperatorToken.Text,
                        file, Line(op.OperatorToken), summary));
                    break;
                case ConversionOperatorDeclarationSyntax co:
                    string conv = co.ImplicitOrExplicitKeyword.Text;
                    type.Members.Add(new MemberEntry("operator",
                        $"{mods}{conv} operator {Text.Clean(co.Type)}{Text.Params(co.ParameterList)}",
                        $"{type.Key}.{conv} operator {Text.Clean(co.Type)}({Text.ParamTypes(co.ParameterList)})",
                        $"{full}|{conv} operator|{Text.ParamNames(co.ParameterList)}", conv + " operator", file, Line(co.OperatorKeyword), summary));
                    break;
            }
        }
    }

    private static string? MemberName(MemberDeclarationSyntax m) => m switch
    {
        PropertyDeclarationSyntax p => p.Identifier.Text,
        FieldDeclarationSyntax f => f.Declaration.Variables.FirstOrDefault()?.Identifier.Text,
        _ => null,
    };

    private static bool IsTypeVisible(MemberDeclarationSyntax t)
    {
        var mods = t.Modifiers;
        if (mods.Any(SyntaxKind.PublicKeyword))
        {
            return true;
        }

        // A protected nested type is part of the surface only when its container can be derived from.
        return mods.Any(SyntaxKind.ProtectedKeyword) && !mods.Any(SyntaxKind.PrivateKeyword) &&
               t.Parent is ClassDeclarationSyntax c && !c.Modifiers.Any(SyntaxKind.SealedKeyword) && !c.Modifiers.Any(SyntaxKind.StaticKeyword);
    }

    private static bool IsMemberVisible(MemberDeclarationSyntax m, TypeEntry type, bool isInterface)
    {
        var mods = m.Modifiers;
        if (isInterface)
        {
            return !mods.Any(SyntaxKind.PrivateKeyword) && !mods.Any(SyntaxKind.InternalKeyword) && !mods.Any(SyntaxKind.ProtectedKeyword);
        }

        if (mods.Any(SyntaxKind.PublicKeyword))
        {
            return true;
        }

        return mods.Any(SyntaxKind.ProtectedKeyword) && !mods.Any(SyntaxKind.PrivateKeyword) &&
               type.DeclKind == TypeDeclKind.Class && !type.Kind.Contains("sealed") && !type.IsStatic;
    }

    private static bool HasAttribute(SyntaxList<AttributeListSyntax> lists, string name) =>
        lists.SelectMany(l => l.Attributes).Any(a => a.Name.ToString() is var n && (n == name || n == name + "Attribute" || n.EndsWith("." + name)));

    private static SyntaxToken Identifier(MemberDeclarationSyntax d) => d switch
    {
        BaseTypeDeclarationSyntax b => b.Identifier,
        DelegateDeclarationSyntax dd => dd.Identifier,
        _ => d.GetFirstToken(),
    };

    private static string TypeName(MemberDeclarationSyntax d) => d switch
    {
        TypeDeclarationSyntax t => t.Identifier.Text + (t.TypeParameterList?.ToString() ?? ""),
        DelegateDeclarationSyntax dd => dd.Identifier.Text + (dd.TypeParameterList?.ToString() ?? ""),
        BaseTypeDeclarationSyntax b => b.Identifier.Text,
        _ => "?",
    };

    private static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    /// <summary>
    /// Members the compiler adds without a declaration: parameterless constructors of structs and of classes that
    /// declare none, and the record members (equality, ToString, Deconstruct, clone).
    /// </summary>
    public bool IsImplicitMember(ApiEntry entry)
    {
        if (entry.Member is null)
        {
            return false;
        }

        var type = PublicTypes.FirstOrDefault(t => t.FullName == entry.Type);
        if (type is null)
        {
            return false;
        }

        string simple = type.Name.Split('.').Last();
        if (entry.Member == simple && entry.ParamNames == "()")
        {
            return type.DeclKind == TypeDeclKind.Struct ||
                   (type.DeclKind == TypeDeclKind.Class && !type.IsStatic && !type.HasInstanceCtor);
        }

        if (!type.IsRecord)
        {
            return false;
        }

        // Only the exact shapes the compiler synthesises; any other overload must be declared.
        int arity = entry.ParamNames is null ? -1 : entry.ParamNames == "()" ? 0 : entry.ParamNames.Count(c => c == ',') + 1;
        return entry.Member switch
        {
            "Equals" or "PrintMembers" => arity == 1,
            "GetHashCode" or "ToString" or "<Clone>$" => arity == 0,
            "operator ==" or "operator !=" => arity == 2,
            "EqualityContract" => arity == -1,
            "Deconstruct" => type.IsPositional,
            _ => false,
        };
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// Text helpers
// ---------------------------------------------------------------------------------------------------------------------

internal static class Text
{
    /// <summary>Source text of a node with attributes, comments and line breaks removed.</summary>
    public static string Clean(SyntaxNode node)
    {
        var stripped = node.ReplaceNodes(node.DescendantNodesAndSelf().OfType<AttributeListSyntax>(), (_, _) => null!);
        string s = string.Concat(stripped.DescendantTokens().Select(t => t.Text + (t.TrailingTrivia.Any(IsSpace) || t.TrailingTrivia.Any(IsBreak) ? " " : "")));
        return Regex.Replace(s, @"\s+", " ").Trim();

        static bool IsSpace(SyntaxTrivia t) => t.IsKind(SyntaxKind.WhitespaceTrivia);
        static bool IsBreak(SyntaxTrivia t) => t.IsKind(SyntaxKind.EndOfLineTrivia);
    }

    public static string Params(BaseParameterListSyntax list)
    {
        string inner = string.Join(", ", list.Parameters.Select(p => Clean(p.WithAttributeLists(default))));
        return list is BracketedParameterListSyntax ? $"[{inner}]" : $"({inner})";
    }

    public static string ParamTypes(BaseParameterListSyntax list) =>
        string.Join(", ", list.Parameters.Select(p =>
            string.Join(" ", p.Modifiers.Where(m => !m.IsKind(SyntaxKind.ThisKeyword)).Select(m => m.Text)
                .Append(p.Type is null ? "" : Clean(p.Type))).Trim()));

    /// <summary>
    /// Cross-check key for a parameter list: each parameter's name and normalised type, so overloads that share
    /// parameter names (span and sequence, for example) still get distinct keys.
    /// </summary>
    public static string ParamNames(BaseParameterListSyntax list) =>
        "(" + string.Join(",", list.Parameters.Select(p =>
            p.Identifier.Text + ":" + NormaliseType(string.Join(" ", p.Modifiers.Select(m => m.Text)) + " " + (p.Type is null ? "" : Clean(p.Type))))) + ")";

    /// <summary>
    /// Makes source types (as written) and PublicAPI types (fully qualified, with nullability marks) comparable: drops
    /// namespace and container qualifiers, <c>this</c> and <c>scoped</c>, <c>?</c>, <c>!</c> and whitespace.
    /// </summary>
    public static string NormaliseType(string type)
    {
        string s = Regex.Replace(type, @"\b(this|scoped)\s+", "");
        s = Regex.Replace(s, @"\b(?:[A-Za-z_]\w*\.)+(?=[A-Za-z_])", "");
        s = s.Replace("!", "");
        return Regex.Replace(s, @"\s+", "");
    }

    public static string Modifiers(SyntaxTokenList mods, bool isInterface)
    {
        var keep = mods.Where(m => m.Kind() is SyntaxKind.StaticKeyword or SyntaxKind.AbstractKeyword or SyntaxKind.VirtualKeyword
            or SyntaxKind.OverrideKeyword or SyntaxKind.ConstKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.RequiredKeyword
            or SyntaxKind.ProtectedKeyword);
        string s = string.Join(" ", keep.Select(m => m.Text));
        return s.Length == 0 ? "" : s + " ";
    }

    public static string Accessors(AccessorListSyntax? list, ArrowExpressionClauseSyntax? body)
    {
        if (list is null)
        {
            return body is null ? "" : "{ get; }";
        }

        var parts = list.Accessors
            .Where(a => !a.Modifiers.Any(m => m.Kind() is SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword) ||
                        a.Modifiers.Any(SyntaxKind.ProtectedKeyword) && !a.Modifiers.Any(SyntaxKind.PrivateKeyword))
            .Select(a => (a.Modifiers.Count > 0 ? string.Join(" ", a.Modifiers.Select(m => m.Text)) + " " : "") + a.Keyword.Text + ";");
        return "{ " + string.Join(" ", parts) + " }";
    }
}

internal static class Docs
{
    public static string Summary(SyntaxNode node) => Element(node, "summary", null);

    public static string Param(SyntaxNode node, string name) => Element(node, "param", name);

    private static string Element(SyntaxNode node, string element, string? name)
    {
        var trivia = node.GetLeadingTrivia().Select(t => t.GetStructure()).OfType<DocumentationCommentTriviaSyntax>().FirstOrDefault();
        if (trivia is null)
        {
            return "";
        }

        string xml = Regex.Replace(trivia.ToFullString(), @"^\s*///", "", RegexOptions.Multiline);
        try
        {
            var root = XElement.Parse("<doc>" + xml + "</doc>", LoadOptions.PreserveWhitespace);
            var el = root.Elements(element).FirstOrDefault(e => name is null || (string?)e.Attribute("name") == name);
            return el is null ? "" : Flatten(el);
        }
        catch (System.Xml.XmlException)
        {
            return "";
        }
    }

    private static string Flatten(XElement el)
    {
        var sb = new StringBuilder();
        foreach (var n in el.Nodes())
        {
            switch (n)
            {
                case XText t:
                    sb.Append(t.Value);
                    break;
                case XElement e when e.Name == "see" || e.Name == "seealso":
                    string target = (string?)e.Attribute("cref") ?? (string?)e.Attribute("langword") ?? (string?)e.Attribute("href") ?? "";
                    sb.Append(e.Value.Length > 0 ? e.Value : Regex.Replace(target, @"^[A-Z]:", "").Split('(')[0]);
                    break;
                case XElement e when e.Name == "paramref" || e.Name == "typeparamref":
                    sb.Append((string?)e.Attribute("name"));
                    break;
                case XElement e:
                    sb.Append(Flatten(e));
                    break;
            }
        }

        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    /// <summary>The first sentence of a summary, used only when api-descriptions.txt has no entry.</summary>
    public static string FirstSentence(string summary)
    {
        var m = Regex.Match(summary, @"^.*?[.:;](?=\s|$)");
        return m.Success ? m.Value : summary;
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// PublicAPI.*.txt
// ---------------------------------------------------------------------------------------------------------------------

internal sealed record ApiEntry(string Raw, string Type, string? Member, string? ParamNames, string? Value)
{
    public string Key => Member is null ? Type : ParamNames is null ? $"{Type}|{Member}" : $"{Type}|{Member}|{ParamNames}";
}

internal sealed class PublicApiFile
{
    private static readonly HashSet<string> Prefixes = ["override", "static", "const", "abstract", "virtual", "sealed", "readonly", "new", "extern"];

    public List<ApiEntry> Entries { get; } = [];

    public List<string> Files { get; } = [];

    public static PublicApiFile Load(string libraryDir)
    {
        var api = new PublicApiFile();
        foreach (string name in new[] { "PublicAPI.Shipped.txt", "PublicAPI.Unshipped.txt" })
        {
            string path = Path.Combine(libraryDir, name);
            if (!File.Exists(path))
            {
                continue;
            }

            api.Files.Add(name);
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("*REMOVED*", StringComparison.Ordinal))
                {
                    continue;
                }

                api.Entries.Add(Parse(line));
            }
        }

        return api;
    }

    /// <summary>Text after this prefix on an enum member line, e.g. "3" in "X.Name = 3 -> X".</summary>
    public string? EnumValue(string typeFullName, string member) =>
        Entries.FirstOrDefault(e => e.Type == typeFullName && e.Member == member && e.ParamNames is null)?.Value;

    private static ApiEntry Parse(string raw)
    {
        string s = raw.TrimStart('~');
        while (s.IndexOf(' ') is var sp and > 0 && Prefixes.Contains(s[..sp]))
        {
            s = s[(sp + 1)..];
        }

        int arrow = s.IndexOf(" -> ", StringComparison.Ordinal);
        if (arrow < 0)
        {
            return new ApiEntry(raw, s, null, null, null);
        }

        string lhs = s[..arrow];
        int paren = lhs.IndexOf('(');
        int bracket = lhs.IndexOf('[');
        int eq = lhs.IndexOf(" = ", StringComparison.Ordinal);
        string? value = null;
        if (eq >= 0 && (paren < 0 || eq < paren))
        {
            value = lhs[(eq + 3)..];
            lhs = lhs[..eq];
            paren = -1;
        }

        if (paren >= 0 && (bracket < 0 || paren < bracket))
        {
            string head = lhs[..paren];
            string args = lhs[(paren + 1)..lhs.LastIndexOf(')')];
            var (type, member) = SplitHead(head);
            return new ApiEntry(raw, type, member, "(" + string.Join(",", SplitTopLevel(args).Select(ParamName)) + ")", value);
        }

        foreach (string accessor in new[] { ".get", ".set", ".init", ".add", ".remove" })
        {
            if (lhs.EndsWith(accessor, StringComparison.Ordinal))
            {
                lhs = lhs[..^accessor.Length];
                break;
            }
        }

        if (lhs.EndsWith(']'))
        {
            int open = lhs.IndexOf(".this[", StringComparison.Ordinal);
            string args = lhs[(open + 6)..^1];
            return new ApiEntry(raw, lhs[..open], "this", "(" + string.Join(",", SplitTopLevel(args).Select(ParamName)) + ")", value);
        }

        int dot = LastTopLevelDot(lhs);
        return new ApiEntry(raw, lhs[..dot], lhs[(dot + 1)..], null, value);
    }

    private static (string Type, string Member) SplitHead(string head)
    {
        foreach (string conv in new[] { "implicit operator", "explicit operator" })
        {
            int i = head.IndexOf("." + conv + " ", StringComparison.Ordinal);
            if (i >= 0)
            {
                return (head[..i], conv);
            }
        }

        int op = head.IndexOf(".operator ", StringComparison.Ordinal);
        if (op >= 0)
        {
            return (head[..op], head[(op + 1)..]);
        }

        int dot = LastTopLevelDot(head);
        string member = head[(dot + 1)..];
        int generic = member.IndexOf('<');
        if (generic > 0 && member != "<Clone>$")
        {
            member = member[..generic];
        }

        return (head[..dot], member);
    }

    private static int LastTopLevelDot(string s)
    {
        int depth = 0;
        for (int i = s.Length - 1; i >= 0; i--)
        {
            char c = s[i];
            if (c is '>' or ')' or ']') depth++;
            else if (c is '<' or '(' or '[') depth--;
            else if (c == '.' && depth == 0) return i;
        }

        return -1;
    }

    private static IEnumerable<string> SplitTopLevel(string s)
    {
        if (s.Trim().Length == 0)
        {
            yield break;
        }

        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '<' or '(' or '[') depth++;
            else if (c is '>' or ')' or ']') depth--;
            else if (c == ',' && depth == 0)
            {
                yield return s[start..i];
                start = i + 1;
            }
        }

        yield return s[start..];
    }

    private static string ParamName(string p)
    {
        int eq = p.IndexOf(" = ", StringComparison.Ordinal);
        if (eq >= 0)
        {
            p = p[..eq];
        }

        p = p.Trim();
        int space = p.LastIndexOf(' ');
        return p[(space + 1)..] + ":" + Text.NormaliseType(p[..Math.Max(space, 0)]);
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// api-descriptions.txt
// ---------------------------------------------------------------------------------------------------------------------

internal sealed class Descriptions
{
    private readonly Dictionary<string, string> _text = new(StringComparer.Ordinal);
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);

    public Dictionary<string, string> Placeholders { get; } = new(StringComparer.Ordinal);

    public HashSet<string> ValueTables { get; } = new(StringComparer.Ordinal);

    public List<(string Name, string Role)> Internals { get; } = [];

    public List<string> NamespaceOrder { get; } = [];

    public List<(string Key, string Summary)> Fallbacks { get; } = [];

    public static Descriptions Load(string path)
    {
        var d = new Descriptions();
        if (!File.Exists(path))
        {
            return d;
        }

        int n = 0;
        foreach (string raw in File.ReadAllLines(path))
        {
            n++;
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("!order ", StringComparison.Ordinal))
            {
                d.NamespaceOrder.AddRange(line[7..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                continue;
            }

            if (line.StartsWith("!values ", StringComparison.Ordinal))
            {
                d.ValueTables.Add(line[8..].Trim());
                continue;
            }

            int sep = line.IndexOf(" => ", StringComparison.Ordinal);
            if (sep < 0)
            {
                throw new FormatException($"{path}:{n}: expected '<key> => <text>'.");
            }

            string key = line[..sep].Trim();
            string text = line[(sep + 4)..].Trim();
            if (key.StartsWith("!placeholder ", StringComparison.Ordinal))
            {
                d.Placeholders[key[13..].Trim()] = text;
            }
            else if (key.StartsWith("!internal ", StringComparison.Ordinal))
            {
                d.Internals.Add((key[10..].Trim(), text));
            }
            else if (!d._text.TryAdd(key, text))
            {
                throw new FormatException($"{path}:{n}: duplicate key '{key}'.");
            }
        }

        return d;
    }

    public bool IsPlaceholder(TypeEntry t) => Placeholders.ContainsKey(t.Key);

    /// <summary>Hand-written text for a key; else the first sentence of the XML summary, recorded as a fallback.</summary>
    public string For(string key, string summary)
    {
        if (_text.TryGetValue(key, out string? text))
        {
            _used.Add(key);
            return text;
        }

        Fallbacks.Add((key, summary));
        return Docs.FirstSentence(summary);
    }

    public bool Has(string key) => _text.ContainsKey(key);

    /// <summary>Reports keys with no matching symbol, and (with --strict) symbols with no hand-written text.</summary>
    public bool Validate(SourceModel model)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in model.PublicTypes)
        {
            known.Add(t.Key);
            foreach (var m in t.Members)
            {
                known.Add(m.Key);
            }
        }

        var orphans = _text.Keys.Where(k => !known.Contains(k)).ToList();
        orphans.AddRange(Placeholders.Keys.Where(k => !known.Contains(k)));
        orphans.AddRange(ValueTables.Where(k => !known.Contains(k)));
        orphans.AddRange(Internals.Where(i => model.AllTypes.All(t => t.Name.Split('.').Last() != i.Name)).Select(i => "!internal " + i.Name));
        foreach (string o in orphans)
        {
            Console.WriteLine($"    ORPHAN description key (no such symbol): {o}");
        }

        Console.WriteLine($"Description keys with no symbol: {orphans.Count}");
        return orphans.Count == 0;
    }

    public bool ReportFallbacks(bool strict)
    {
        Console.WriteLine($"Symbols using the XML summary instead of a hand-written description: {Fallbacks.Count}");
        foreach (var (key, _) in Fallbacks)
        {
            Console.WriteLine($"    NO DESCRIPTION {key}");
        }

        return !strict || Fallbacks.Count == 0;
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// Output
// ---------------------------------------------------------------------------------------------------------------------

internal static class IndexWriter
{
    public static string WriteTsv(SourceModel model, PublicApiFile api)
    {
        var sb = new StringBuilder();
        sb.Append("# Generated by docs/tools/ApiIndex. Do not edit; see docs/tools/README.md.\n");
        sb.Append("location\tkind\tcontainer\tsignature\n");
        foreach (var t in model.PublicTypes.OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            sb.Append($"{t.File}:{t.Line}\t{t.Kind}\t{t.Namespace}\t{t.Name}\n");
            foreach (var m in t.Members)
            {
                string sig = m.Signature;
                if (m.Kind == "enum member" && !sig.Contains(" = ") && api.EnumValue(t.FullName, m.Name) is { } v)
                {
                    sig += " = " + v;
                }

                sb.Append($"{m.File}:{m.Line}\t{m.Kind}\t{t.FullName}\t{sig}\n");
            }
        }

        return sb.ToString();
    }
}

internal static class MarkdownWriter
{
    private const string SymbolsBegin = "<!-- generated:symbol-index:begin -->";
    private const string SymbolsEnd = "<!-- generated:symbol-index:end -->";
    private const string InternalsBegin = "<!-- generated:key-internals:begin -->";
    private const string InternalsEnd = "<!-- generated:key-internals:end -->";
    private const string SourcePrefix = "../src/EccentricWare.Web3.RPC/";

    public const string MarkerTemplate = SymbolsBegin + "\n" + SymbolsEnd + "\n" + InternalsBegin + "\n" + InternalsEnd + "\n";

    public static string Apply(string doc, SourceModel model, PublicApiFile api, Descriptions d)
    {
        string symbols = Symbols(model, api, d);
        string internals = Internals(model, d);
        doc = Replace(doc, SymbolsBegin, SymbolsEnd, symbols);
        doc = Replace(doc, InternalsBegin, InternalsEnd, internals);
        return doc;
    }

    private static string Replace(string doc, string begin, string end, string body)
    {
        int b = doc.IndexOf(begin, StringComparison.Ordinal);
        int e = doc.IndexOf(end, StringComparison.Ordinal);
        if (b < 0 || e < b)
        {
            Console.Error.WriteLine($"Markers {begin} / {end} not found in docs/start-here.md; section not written.");
            return doc;
        }

        return doc[..(b + begin.Length)] + "\n" + body + doc[e..];
    }

    private static string Loc(string file, int line)
    {
        string rel = file.StartsWith("src/EccentricWare.Web3.RPC/", StringComparison.Ordinal) ? file["src/EccentricWare.Web3.RPC/".Length..] : file;
        return $"[{rel}:{line}]({SourcePrefix}{rel}#L{line})";
    }

    private static string Cell(string s) => s.Replace("|", "\\|");

    private static string Anchor(string heading) =>
        Regex.Replace(heading.ToLowerInvariant(), @"[^a-z0-9 _-]", "").Replace(' ', '-');

    private static string Symbols(SourceModel model, PublicApiFile api, Descriptions d)
    {
        var sb = new StringBuilder();
        var groups = model.PublicTypes.GroupBy(t => t.Namespace)
            .OrderBy(g => Order(d, g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal);
        foreach (var g in groups)
        {
            var types = g.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
            sb.Append($"\n### {g.Key}\n\n");
            sb.Append("| Type | Kind | Location | Description |\n|---|---|---|---|\n");
            foreach (var t in types)
            {
                string desc = d.For(t.Key, t.Summary);
                bool detailed = !d.IsPlaceholder(t) && (t.DeclKind != TypeDeclKind.Enum || d.ValueTables.Contains(t.Key)) && t.Members.Count > 0;
                string name = detailed ? $"[{t.Name}](#{Anchor(t.Name)})" : t.Name;
                if (d.IsPlaceholder(t))
                {
                    desc = $"Placeholder until {d.Placeholders[t.Key]}. {desc}";
                }

                if (t.DeclKind == TypeDeclKind.Enum && !d.ValueTables.Contains(t.Key))
                {
                    desc += " Members: " + string.Join(", ", t.Members.Select(m => m.Name)) + ".";
                }

                sb.Append($"| {name} | {t.Kind} | {Loc(t.File, t.Line)} | {Cell(desc)} |\n");
            }

            foreach (var t in types.Where(t => !d.IsPlaceholder(t) && t.Members.Count > 0))
            {
                if (t.DeclKind == TypeDeclKind.Enum)
                {
                    if (!d.ValueTables.Contains(t.Key))
                    {
                        continue;
                    }

                    sb.Append($"\n#### {t.Name}\n\n{t.Kind}, {Loc(t.File, t.Line)}\n\n| Member | Value | Line | Description |\n|---|---|---|---|\n");
                    foreach (var m in t.Members)
                    {
                        string value = api.EnumValue(t.FullName, m.Name) ?? "";
                        sb.Append($"| `{m.Name}` | {value} | {m.Line} | {Cell(d.For(m.Key, m.Summary))} |\n");
                    }

                    continue;
                }

                sb.Append($"\n#### {t.Name}\n\n{t.Kind}, {Loc(t.File, t.Line)}\n\n| Member | Line | Description |\n|---|---|---|\n");
                foreach (var m in t.Members)
                {
                    string where = m.File == t.File ? m.Line.ToString() : $"{m.File[(m.File.LastIndexOf('/') + 1)..]}:{m.Line}";
                    sb.Append($"| `{Cell(m.Signature)}` | {where} | {Cell(d.For(m.Key, m.Summary))} |\n");
                }
            }
        }

        sb.Append('\n');
        return sb.ToString();
    }

    private static int Order(Descriptions d, string ns)
    {
        string rel = ns == "EccentricWare.Web3.RPC" ? "(root)" : TypeEntry.Relative(ns);
        int i = d.NamespaceOrder.IndexOf(rel);
        return i < 0 ? int.MaxValue : i;
    }

    private static string Internals(SourceModel model, Descriptions d)
    {
        var sb = new StringBuilder("\n| Type | Kind | Location | Role |\n|---|---|---|---|\n");
        foreach (var (name, role) in d.Internals)
        {
            var t = model.AllTypes.FirstOrDefault(t => t.Name.Split('.').Last() == name);
            if (t is null)
            {
                continue;
            }

            sb.Append($"| {t.Name} | {t.Kind} | {Loc(t.File, t.Line)} | {Cell(role)} |\n");
        }

        sb.Append('\n');
        return sb.ToString();
    }
}
