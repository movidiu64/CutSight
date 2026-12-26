#:package Microsoft.CodeAnalysis.CSharp@5.0.0
#:project ../src/CutSight.Core/CutSight.Core.csproj
#:property PublishAot=false

// The texts CutSight shows and their translations (src/CutSight.Core/Languages/*.po). Finds every text in the code - what
// becomes a LocalText, and {l:T …} in XAML - and compares them with the files.
//
//   dotnet run tools/texts.cs                 check: exit code 1 when a translation is missing or wrong
//   dotnet run tools/texts.cs -- --update     add the new texts to the files, untranslated, and drop those no longer used
//   dotnet run tools/texts.cs -- --list       print the texts not translated yet
//
// Build the App and the Desktop first: the references and the code made from XAML come from there.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CutSight.Core.Languages;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

string root = Directory.GetCurrentDirectory();
if (!File.Exists(Path.Combine(root, "tools", "texts.cs")))
{
    Console.Error.WriteLine("Run it from the folder of the repository.");
    return 2;
}

var texts = new Dictionary<string, string>(StringComparer.Ordinal); // pattern -> the first file it is in
var problems = new List<string>();
foreach (string project in new[] { "CutSight.Core", "CutSight.App", "CutSight.Desktop" })
    ReadCode(Path.Combine(root, "src", project), project);
foreach (var part in CutSight.Core.GCode.CodeReference.TableTexts()) Add(part.Pattern, "the tables of docs/controls (tips in Notepad++)");
foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src", "CutSight.App"), "*.xaml").Order(StringComparer.Ordinal)
    .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "CutSight.Desktop"), "*.axaml").Order(StringComparer.Ordinal)))
{
    foreach (Match match in Regex.Matches(File.ReadAllText(file), @"\{l:T '((?:[^'\\]|\\.)*)'\}"))
        Add(System.Net.WebUtility.HtmlDecode(match.Groups[1].Value).Replace("\\'", "'").Replace("{", "{{").Replace("}", "}}"), Path.GetFileName(file));
}

foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src", "CutSight.Core", "Languages"), "*.po").Order(StringComparer.Ordinal))
{
    string name = Path.GetFileName(file);
    var entries = PoFile.Read(File.ReadAllText(file));
    var known = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var (id, text) in entries)
    {
        if (!known.TryAdd(id, text)) problems.Add($"{name}: twice: {id}");
    }
    if (args.Contains("--update"))
    {
        File.WriteAllText(file, Write(known.GetValueOrDefault("") ?? "", known));
        Console.WriteLine($"{name}: {texts.Count} texts, {texts.Keys.Count(t => known.GetValueOrDefault(t, "") == "")} to translate, {known.Keys.Count(k => k != "" && !texts.ContainsKey(k))} dropped");
        continue;
    }
    var missing = texts.Keys.Where(t => known.GetValueOrDefault(t, "") == "").ToList();
    if (args.Contains("--list"))
    {
        foreach (string text in missing) Console.WriteLine($"{texts[text]}\t{PoFile.Quote(text)}");
        continue;
    }
    problems.AddRange(missing.Select(t => $"{name}: not translated ({texts[t]}): {t}"));
    problems.AddRange(known.Keys.Where(k => k != "" && !texts.ContainsKey(k)).Select(k => $"{name}: no longer used: {k}"));
    foreach (var (id, text) in known)
    {
        if (id == "" || text == "") continue;
        // Values may change places, be repeated or be used for their number only, but none may appear that is not there.
        var (before, after) = (Values(id), Values(text));
        if (after is null) problems.Add($"{name}: not a pattern: {text}");
        else if (after.Except(before!).Any()) problems.Add($"{name}: a value that is not in the English text: {text}");
        else if (before!.Except(after).Any()) problems.Add($"{name}: a value is missing: {text}");
    }
}
foreach (string problem in problems) Console.WriteLine(problem);
if (problems.Count > 0) return 1;
if (args.Length == 0) Console.WriteLine($"{texts.Count} texts, all translated");
return 0;

void Add(string pattern, string file)
{
    if (pattern.Any(char.IsLetter)) texts.TryAdd(pattern, file);
}

static HashSet<int>? Values(string pattern)
{
    try
    {
        LocalText.Format(pattern, [.. Enumerable.Repeat<object>(1, 20)]).In(Language.Romanian);
    }
    catch (FormatException)
    {
        return null;
    }
    return [.. Regex.Matches(pattern.Replace("{{", "").Replace("}}", ""), @"\{(\d+)").Select(m => int.Parse(m.Groups[1].Value))];
}

string Write(string header, Dictionary<string, string> known)
{
    var into = new StringBuilder();
    into.Append("msgid \"\"\nmsgstr \"\"\n");
    foreach (string line in header.Split('\n', StringSplitOptions.RemoveEmptyEntries)) into.Append(PoFile.Quote(line + "\n")).Append('\n');
    foreach (var file in texts.GroupBy(t => t.Value).OrderBy(g => g.Key, StringComparer.Ordinal))
    {
        into.Append($"\n# ---- {file.Key}\n");
        foreach (var (text, _) in file)
            into.Append($"\nmsgid {PoFile.Quote(text)}\nmsgstr {PoFile.Quote(known.GetValueOrDefault(text, ""))}\n");
    }
    return into.ToString();
}

void ReadCode(string folder, string project)
{
    var start = new ProcessStartInfo("dotnet", ["msbuild", Path.Combine(folder, project + ".csproj"), "-t:ResolveReferences;FindReferenceAssembliesForReferences", "-p:Configuration=Release", "-getItem:ReferencePathWithRefAssemblies"])
        { RedirectStandardOutput = true };
    using var process = Process.Start(start)!;
    string output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    var references = JsonDocument.Parse(output).RootElement.GetProperty("Items").GetProperty("ReferencePathWithRefAssemblies").EnumerateArray()
        .Select(r => r.GetProperty("FullPath").GetString()!).Where(File.Exists).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
    var options = new CSharpParseOptions(LanguageVersion.Preview);
    string made = Path.Combine(folder, "obj", "Release");
    var trees = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
        .Where(f => !Path.GetRelativePath(folder, f).StartsWith("obj", StringComparison.Ordinal) && !Path.GetRelativePath(folder, f).StartsWith("bin", StringComparison.Ordinal)
            || f.StartsWith(made, StringComparison.Ordinal) && (f.EndsWith(".g.cs", StringComparison.Ordinal) || f.EndsWith("GlobalUsings.g.cs", StringComparison.Ordinal)))
        .Order(StringComparer.Ordinal).Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), options, f)).ToList();
    var compilation = CSharpCompilation.Create(project, trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    var type = compilation.GetTypeByMetadataName("CutSight.Core.Languages.LocalText") ?? throw new InvalidOperationException("LocalText was not found: build the App first.");
    foreach (var tree in trees)
    {
        string file = Path.GetFileName(tree.FilePath);
        if (file is "LocalText.cs" or "T.cs") continue;
        var model = compilation.GetSemanticModel(tree);
        foreach (var node in tree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
        {
            if (node is InvocationExpressionSyntax call && call.ArgumentList.Arguments.Count > 0
                && model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Format" } method && SymbolEqualityComparer.Default.Equals(method.ContainingType, type))
            {
                Take(call.ArgumentList.Arguments[0].Expression, isPattern: true);
                continue;
            }
            if (node is CastExpressionSyntax cast && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(cast.Type).Type, type)
                && model.GetTypeInfo(cast.Expression).Type is { SpecialType: SpecialType.System_String })
            {
                Take(cast.Expression, isPattern: false);
                continue;
            }
            // (title, hint) = … switch { … }: the parts turn into texts only after the choice, where they cannot be seen.
            if (node is AssignmentExpressionSyntax { Right: not TupleExpressionSyntax } parts && model.GetTypeInfo(parts.Left).Type is INamedTypeSymbol { IsTupleType: true } into
                && model.GetTypeInfo(parts.Right).Type is INamedTypeSymbol { IsTupleType: true } from
                && into.TupleElements.Zip(from.TupleElements).Any(e => SymbolEqualityComparer.Default.Equals(e.First.Type, type) && e.Second.Type.SpecialType == SpecialType.System_String))
                problems.Add($"{Path.GetRelativePath(root, tree.FilePath)}:{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: texts chosen in a tuple are not seen: write one choice for each");
            if (node is ParenthesizedExpressionSyntax || node.Parent is ParenthesizedExpressionSyntax) { if (node is ParenthesizedExpressionSyntax) continue; }
            var info = model.GetTypeInfo(node);
            if (info.Type is { SpecialType: SpecialType.System_String } && SymbolEqualityComparer.Default.Equals(info.ConvertedType, type))
                Take(node, isPattern: false);
        }

        void Take(ExpressionSyntax text, bool isPattern)
        {
            if (model.GetConstantValue(text) is { HasValue: true, Value: string constant })
            {
                Add(isPattern ? constant : constant.Replace("{", "{{").Replace("}", "}}"), file);
                return;
            }
            if (text is ParenthesizedExpressionSyntax around) { Take(around.Expression, isPattern); return; }
            // One of several texts: each on its own, but only as they are written (one with values is put together first).
            ExpressionSyntax[] choices = text switch
            {
                ConditionalExpressionSyntax c => [c.WhenTrue, c.WhenFalse],
                SwitchExpressionSyntax s => [.. s.Arms.Select(a => a.Expression)],
                BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } b => [b.Left, b.Right],
                _ => [],
            };
            if (choices.Length > 0)
            {
                foreach (var choice in choices)
                {
                    if (model.GetConstantValue(choice) is not { HasValue: true, Value: null } && !choice.IsKind(SyntaxKind.ThrowExpression)
                        && (choice is not InterpolatedStringExpressionSyntax || model.GetConstantValue(choice).HasValue || !Report(choice)))
                        Take(choice, isPattern);
                }
                return;
            }
            var pattern = new StringBuilder();
            int values = 0;
            if (!isPattern && Pieces(text)) Add(pattern.ToString(), file);
            else Report(text);

            bool Report(ExpressionSyntax at)
            {
                if (file == "CodeReference.cs" && at is IdentifierNameSyntax) return true; // the cells of the tables: TableTexts
                problems.Add($"{Path.GetRelativePath(root, tree.FilePath)}:{at.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: a text put together before it can be translated: {at.ToString().Split('\n')[0]}");
                return true;
            }

            // Those not in a call: "0.###" in ToString("0.###") is not a text.
            static IEnumerable<LiteralExpressionSyntax> Literals(ExpressionSyntax value) => value
                .DescendantNodesAndSelf(n => n is not InvocationExpressionSyntax and not ElementAccessExpressionSyntax and not BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression })
                .OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression));

            bool Pieces(ExpressionSyntax part)
            {
                if (part is ParenthesizedExpressionSyntax inside) return Pieces(inside.Expression);
                if (part is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum) return Pieces(sum.Left) && Pieces(sum.Right);
                if (part is not InterpolatedStringExpressionSyntax interpolated) return false;
                foreach (var content in interpolated.Contents)
                {
                    if (content is InterpolatedStringTextSyntax literal) pattern.Append(literal.TextToken.ValueText);
                    else if (content is InterpolationSyntax value)
                    {
                        // An English word that comes in as a value stays English.
                        string at = $"{Path.GetRelativePath(root, tree.FilePath)}:{value.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
                        if (model.GetTypeInfo(value.Expression).Type?.SpecialType == SpecialType.System_String)
                        {
                            if (args.Contains("--strings")) Console.WriteLine($"{at}: {value.Expression}");
                            if (Literals(value.Expression).Any(l => Regex.IsMatch(l.Token.ValueText, "[a-z]{3,}")))
                                problems.Add($"{at}: words in a value are not translated: {value.Expression}");
                        }
                        pattern.Append($"{{{values++}{(value.FormatClause is { } f ? ":" + f.FormatStringToken.ValueText : "")}}}");
                    }
                }
                return true;
            }
        }
    }
}
