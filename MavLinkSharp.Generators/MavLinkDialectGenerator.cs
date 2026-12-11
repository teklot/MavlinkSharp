using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace MavLinkSharp.Generators;

[Generator]
public sealed class MavLinkDialectGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var allXml = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (pair, _) => GetDialectInput(pair.Left, pair.Right))
            .Where(static x => x is not null)
            .Select(static (x, _) => x!);

        var all = allXml.Collect().Combine(context.AnalyzerConfigOptionsProvider.Select(static (p, _) => GetRootNamespace(p)));

        context.RegisterSourceOutput(all, static (spc, source) =>
        {
            var (files, rootNs) = source;
            var inputs = files.ToImmutableArray();
            var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var input in inputs)
            {
                try
                {
                    var doc = XDocument.Parse(input.Content, LoadOptions.None);
                    foreach (var inc in (doc.Root?.Elements("include") ?? Enumerable.Empty<XElement>()))
                    {
                        var val = (inc.Value ?? string.Empty).Trim();
                        if (val.Length > 0) included.Add(Path.GetFileName(val));
                    }
                }
                catch { }
            }

            foreach (var group in inputs.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                var file = group.First();
                var fileName = Path.GetFileName(file.Path);
                var isIncludedByAnother = included.Contains(fileName);
                var shouldGenerate = file.Generate || (!isIncludedByAnother && file.Content.IndexOf("<mavlink", StringComparison.OrdinalIgnoreCase) >= 0);
                if (!shouldGenerate) continue;
                try
                {
                    var model = DialectModel.Load(file, inputs);
                    var code = CodeEmitter.Emit(model, rootNs);
                    spc.AddSource(model.HintName + ".g.cs", SourceText.From(code, Encoding.UTF8));
                }
                catch (Exception ex)
                {
                    spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.GenerationFailed, Location.None, file.Path, ex.Message));
                }
            }
        });
    }

    private static DialectInput? GetDialectInput(AdditionalText text, AnalyzerConfigOptionsProvider provider)
    {
        var options = provider.GetOptions(text);
        options.TryGetValue("build_metadata.AdditionalFiles.MavLinkDialect", out var mavLinkDialect);
        options.TryGetValue("build_metadata.MavLinkDialect.MavLinkDialect", out var mavLinkDialect2);
        var ext = Path.GetExtension(text.Path);
        var isXml = ext.Equals(".xml", StringComparison.OrdinalIgnoreCase);
        if (!isXml) return null;

        var marked = string.Equals(mavLinkDialect, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mavLinkDialect2, "true", StringComparison.OrdinalIgnoreCase);
        var hasConfig = options.TryGetValue("build_metadata.AdditionalFiles.ClassName", out _)
            || options.TryGetValue("build_metadata.AdditionalFiles.Namespace", out _)
            || options.TryGetValue("build_metadata.AdditionalFiles.MessageIds", out _);
        var nameMarked = text.Path.EndsWith(".mavlink.xml", StringComparison.OrdinalIgnoreCase);

        var content = text.GetText()?.ToString();
        if (content == null) return null;

        var looksLikeMavlink = content.IndexOf("<mavlink", StringComparison.OrdinalIgnoreCase) >= 0;
        if (!looksLikeMavlink && !marked && !hasConfig && !nameMarked) return null;

        // Generate only for explicitly marked roots (or .mavlink.xml / config-bearing files).
        // Other mavlink XML AdditionalFiles are kept as include-resolution inputs only.
        var generate = marked || hasConfig || nameMarked;

        options.TryGetValue("build_metadata.AdditionalFiles.ClassName", out var className);
        options.TryGetValue("build_metadata.AdditionalFiles.Namespace", out var ns);
        options.TryGetValue("build_metadata.AdditionalFiles.MessageIds", out var messageIds);
        return new DialectInput(text.Path, content, className, ns, messageIds, generate);
    }

    private static string? GetRootNamespace(AnalyzerConfigOptionsProvider provider)
    {
        provider.GlobalOptions.TryGetValue("build_property.MavLinkGeneratorRootNamespace", out var rootNs);
        provider.GlobalOptions.TryGetValue("build_property.RootNamespace", out var fallback);
        return string.IsNullOrWhiteSpace(rootNs) ? fallback : rootNs;
    }
}

internal static class Diagnostics
{
    public static readonly DiagnosticDescriptor GenerationFailed = new(
        "MAVLINKGEN001",
        "MAVLink generator failed",
        "Failed to generate MAVLink dialect from '{0}': {1}",
        "MavLinkSharp.Generators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}

public sealed class DialectInput
{
    public DialectInput(string path, string content, string? className, string? ns, string? messageIds, bool generate)
    {
        Path = path;
        Content = content;
        ClassName = className;
        Namespace = ns;
        MessageIds = messageIds;
        Generate = generate;
    }

    public string Path { get; }
    public string Content { get; }
    public string? ClassName { get; }
    public string? Namespace { get; }
    public string? MessageIds { get; }
    public bool Generate { get; }
}

