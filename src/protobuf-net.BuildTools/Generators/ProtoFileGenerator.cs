#nullable enable
using Google.Protobuf.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using ProtoBuf.BuildTools.Internal;
using ProtoBuf.Reflection;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ProtoBuf.BuildTools.Generators
{
    /// <summary>
    /// Generates protobuf-net types from .proto schemas
    /// </summary>
    [Generator]
    public sealed class ProtoFileGenerator : ISourceGenerator, ILoggingAnalyzer
    {
        /// <summary>
        /// The spellings accepted for a boolean item-metadata option.
        /// </summary>
        /// <remarks>
        /// <c>CommonCodeGenerator.IsEnabledValue</c> treats <c>1</c>/<c>yes</c>/<c>true</c>/<c>on</c>
        /// as true and <b>everything else</b> as false - so it cannot itself tell "no" from a typo.
        /// Listing the negative spellings here is what lets PBN1900 make that distinction.
        /// </remarks>
        private static readonly string[] Bools = ["1", "0", "yes", "no", "true", "false", "on", "off"];

        /// <summary>
        /// An <c>&lt;AdditionalFiles&gt;</c> item-metadata option whose value is not one of the
        /// accepted spellings.
        /// </summary>
        /// <remarks>
        /// Declared as a descriptor rather than reported through the id-and-strings
        /// <c>Diagnostic.Create(string, string, ...)</c> overload, because the RS2000-family
        /// release-tracking rules discover ids from <see cref="DiagnosticDescriptor"/>
        /// declarations. Reported the other way, this id was invisible to them, and
        /// <c>RS2002</c> - a build error here - said it was recorded in
        /// <c>AnalyzerReleases.Unshipped.md</c> without belonging to anything. Every other id in
        /// this assembly already had a descriptor, so this was the only one affected.
        /// </remarks>
        private static readonly DiagnosticDescriptor UnrecognisedOptionValue = new(
            id: "PBN1900",
            title: "Unrecognised option value",
            messageFormat: "'{0}' is not a recognised value for '{1}'; it will be ignored. Expected one of: {2}.",
            category: "Protobuf",
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        /// <summary>
        /// Renders a <c>major*100 + minor</c> language version as protogen spells it — "12" for
        /// 1200, "7.3" for 703 — dropping a zero minor, since protogen's own parse accepts both
        /// but every existing spelling here omits it.
        /// </summary>
        internal static string Describe(int encoded)
        {
            int major = encoded / 100, minor = encoded % 100;
            return minor == 0
                ? major.ToString(CultureInfo.InvariantCulture)
                : major.ToString(CultureInfo.InvariantCulture) + "."
                    + minor.ToString(CultureInfo.InvariantCulture);
        }

        private event Action<string>? Log;
        event Action<string>? ILoggingAnalyzer.Log
        {
            add => this.Log += value;
            remove => this.Log -= value;
        }

        void ISourceGenerator.Initialize(GeneratorInitializationContext context) { }

        void ISourceGenerator.Execute(GeneratorExecutionContext context)
        {
            try
            {
                // the opt-out, first and before anything else: one property lookup is the whole cost
                // of having protobuf-net's build-time tooling installed but switched off
                if (context.AnalyzerConfigOptions.BuildToolsDisabled()) return;

                var log = Log;
                log?.Invoke($"Execute with debug log enabled");

                Version?
                    pbnetVersion = context.Compilation.GetProtobufNetVersion(),
                    pbnetGrpcVersion = context.Compilation.GetReferenceVersion("protobuf-net.Grpc"),
                    wcfVersion = context.Compilation.GetReferenceVersion("System.ServiceModel.Primitives");

                log?.Invoke($"Referencing protobuf-net {ShowVersion(pbnetVersion)}, protobuf-net.Grpc {ShowVersion(pbnetGrpcVersion)}, WCF {ShowVersion(wcfVersion)}");

                string ShowVersion(Version? version)
                    => version is null ? "(n/a)" : $"v{version}";

                if (log is not null)
                {
                    foreach (var ran in context.Compilation.ReferencedAssemblyNames.OrderBy(x => x.Name))
                    {
                        log($"reference: {ran.Name} v{ran.Version}");
                    }
                }

                var schemas = context.AdditionalFiles.Where(at => at.Path.EndsWith(".proto")).Select(at => new NormalizedAdditionalText(at)).ToImmutableArray();
                if (schemas.IsDefaultOrEmpty)
                {
                    log?.Invoke("No .proto schemas found");
                    return;
                }

                // find anything that matches our files
                CodeGenerator generator;
                string? langver = null;

                switch (context.Compilation.Language)
                {
                    case "C#":
                        generator = CSharpCodeGenerator.Default;
                        if (context.ParseOptions is CSharpParseOptions cs)
                        {
                            langver = cs.LanguageVersion switch
                            {
                                LanguageVersion.CSharp1 => "1",
                                LanguageVersion.CSharp2 => "2",
                                LanguageVersion.CSharp3 => "3",
                                LanguageVersion.CSharp4 => "4",
                                LanguageVersion.CSharp5 => "5",
                                LanguageVersion.CSharp6 => "6",
                                LanguageVersion.CSharp7 => "7",
                                LanguageVersion.CSharp7_1 => "7.1",
                                LanguageVersion.CSharp7_2 => "7.2",
                                LanguageVersion.CSharp7_3 => "7.3",
                                LanguageVersion.CSharp8 => "8",
                                LanguageVersion.CSharp9 => "9",
                                // C# 8 and up are encoded as major*100 + minor (CSharp8 = 800,
                                // CSharp10 = 1000, CSharp12 = 1200), so they can be decoded
                                // arithmetically and need NO named constant. That matters: this
                                // assembly compiles against the Roslyn 4.3.1 baseline, where
                                // LanguageVersion.CSharp12 does not exist - which is the same
                                // reason ProtoModelGenerator spells its floor `(LanguageVersion)1200`.
                                // It also means C# 15 needs no change here.
                                //
                                // The bounds exclude the pseudo-values: Default is 0, and
                                // Latest/LatestMajor/Preview sit at int.MaxValue and just below.
                                // Those map to null - "assume highest" - which is what EVERY
                                // version above 9 used to get, and the only safe answer for a
                                // version we cannot name.
                                //
                                // LanguageVersionMappingTests derives the expectations from the
                                // enum itself rather than restating them, because the first cut
                                // of this assumed the values were 10, 11, 12 and silently matched
                                // nothing at all.
                                _ when (int)cs.LanguageVersion is >= 1000 and < 10000
                                    => Describe((int)cs.LanguageVersion),
                                _ => null
                            };
                        }
                        break;
                    //case "VB": // completely untested, and pretty sure this isn't even a "thing"
                    //    generator = VBCodeGenerator.Default;
                    //    langver = "14.0"; // TODO: lookup from context
                    //    break;
                    default:
                        log?.Invoke($"Unexpected language: {context.Compilation.Language}");
                        return; // nothing doing
                }
                log?.Invoke($"Detected {generator.Name} v{langver}");

                var fileSystem = new AdditionalFilesFileSystem(log, schemas);
                foreach (var schema in schemas)
                {
                    var set = new FileDescriptorSet
                    {
                        FileSystem = fileSystem
                    };

                    // NOT Path.GetFileName: an AdditionalFiles path is a string we are handed, so
                    // its separator is not the host's to assume - see SchemaFileMatcher
                    var name = SchemaFileMatcher.GetFileName(schema.Value.Path);
                    var location = SchemaFileMatcher.GetDirectoryName(schema.Value.Path);
                    log?.Invoke($"Processing '{name}' relative to '{location}'");

                    var userOptions = context.AnalyzerConfigOptions.GetOptions(schema.Value);
                    set.AddImportPath(location);
                    if (userOptions is not null && userOptions.TryGetValue(Literals.AdditionalFileMetadataPrefix + "ImportPaths", out var extraPaths) && !string.IsNullOrWhiteSpace(extraPaths))
                    {
                        var baseUri = new Uri("file://" + schema.Value.Path, UriKind.Absolute);
                        if (extraPaths.IndexOf(',') >= 0)
                        {
                            foreach (var part in extraPaths.Split(','))
                            {
                                AddExtraPath(part);
                            }
                        }
                        else
                        {
                            AddExtraPath(extraPaths);
                        }
                        void AddExtraPath(string? fragment)
                        {
                            fragment = fragment?.Trim();
                            if (!string.IsNullOrWhiteSpace(fragment))
                            {
                                try
                                {
                                    var relative = new Uri(baseUri, fragment);
                                    if (relative.IsAbsoluteUri)
                                    {
                                        var combined = relative.LocalPath;
                                        log?.Invoke($"Adding extra import path '{relative.AbsolutePath}'");
                                        set.AddImportPath(relative.AbsolutePath);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    log?.Invoke($"Failed to add relative path '{fragment}': {ex.Message}");
                                }
                            }
                        }
                    }

                    bool includeInOutput = true;
                    if (userOptions is not null && userOptions.TryGetValue(Literals.AdditionalFileMetadataPrefix + "IncludeInOutput", out var optionValue) && bool.TryParse(optionValue, out var tmpIncludeInOutput))
                    {
                        includeInOutput = tmpIncludeInOutput;
                    }
                    
                    if (!set.Add(name, includeInOutput))
                    {
                        log?.Invoke($"Failed to add '{name}'; skipping");
                        continue;
                    }

                    set.Process();
                    var errors = set.GetErrors();
                    log?.Invoke($"Parsed schema with {errors.Count(x => x.IsError)} errors, {errors.Count(x => x.IsWarning)} warnings, {set.Files.Count} files");
                    foreach (var error in errors)
                    {
                        var position = new LinePosition(error.LineNumber - 1, error.ColumnNumber - 1); // zero index on these positions
                        var span = new LinePositionSpan(position, position);
                        var txt = error.Text;
                        if (txt.IndexOf('\r') < 0 && txt.IndexOf('\n') < 0)
                        {
                            // all on 1 line - we can use the length of txt to construct a span, rather than a single position
                            span = new LinePositionSpan(position, new LinePosition(position.Line, position.Character + txt.Length));
                        }

                        var level = error.IsError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
                        const int ErrorNumberOffset = 1000;
                        log?.Invoke(error.ToString());
                        context.ReportDiagnostic(Diagnostic.Create($"PBN{(error.ErrorNumber + ErrorNumberOffset).ToString("0000", CultureInfo.InvariantCulture)}",
                            "Protobuf", error.Message, level, level, true, error.IsError ? 0 : 2,
                            location: Location.Create(error.File, default, span)));
                    }
                    if (set.Files.Any())
                    {
                        var options = new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase);
                        if (langver is not null) options.Add("langver", langver);

                        // Follow the CONSUMING COMPILATION for nullable reference types: emitting
                        // annotations into a project that has NRT off is noise at best, and the
                        // MemberNotNullWhen we lean on does not exist before .NET 5 - so a project
                        // that never asked for any of it should not have to polyfill anything.
                        // The generator's own default is ON, which is what the CLI and the website
                        // get; here there is a compilation to ask, so we ask it. An explicit
                        // NullableReferenceType on the AdditionalFiles item overrides this below.
                        // It goes in as the DEFAULT ("nrtdefault"), not as "nrt": a schema's own
                        // (pb.csharp).nullable_reference_types outranks an inferred answer, in either
                        // direction, while a person's explicit NullableReferenceType outranks both.
                        if (context.Compilation.Options is CSharpCompilationOptions csCompilationOptions)
                        {
                            var annotated = csCompilationOptions.NullableContextOptions
                                is NullableContextOptions.Enable or NullableContextOptions.Annotations;
                            options.Add("nrtdefault", annotated ? "true" : "false");
                        }

                        var services = pbnetGrpcVersion switch
                        {   // automatically generate services *if* the consumer is referencing either the WCF or gRPC bits
                            not null when wcfVersion is not null => "grpc;wcf",
                            not null => "grpc",
                            null when wcfVersion is not null => "wcf",
                            _ => null,
                        };
                        if (services is not null)
                        {
                            options.Add("services", services);
                        }

                        if (userOptions is not null)
                        {
                            // copy over any keys that we know the tooling might want. The trailing
                            // values are the accepted spellings, where the option has a closed set:
                            // see PBN1900 in AddOption. `Bools` is what IsEnabledValue treats as
                            // true, PLUS the negative spellings it lumps in with "anything else" -
                            // so `ListSet="off"` is honoured silently and `ListSet="of"` is reported
                            AddOption(Literals.AdditionalFileMetadataPrefix + "ListSet", "listset", Bools);
                            AddOption(Literals.AdditionalFileMetadataPrefix + "SubTypes", "subtypes", "default", "sealed", "ignore");
                            AddOption(Literals.AdditionalFileMetadataPrefix + "OneOf", "oneof", "default", "enum");
                            AddOption(Literals.AdditionalFileMetadataPrefix + "Services", "services");
                            AddOption(Literals.AdditionalFileMetadataPrefix + "LangVersion", "langver");
                            AddOption(Literals.AdditionalFileMetadataPrefix + "Package", "package");
                            AddOption(Literals.AdditionalFileMetadataPrefix + "Names", "names", "auto", "original", "noplural");
                            AddOption(Literals.AdditionalFileMetadataPrefix + "Bytes", "bytes");
                            AddOption(Literals.AdditionalFileMetadataPrefix + "NullWrappers", "nullwrappers", Bools);
                            AddOption(Literals.AdditionalFileMetadataPrefix + "CompatLevel", "compatlevel", Bools);
                            AddOption(Literals.AdditionalFileMetadataPrefix + "NullableValueType", "nullablevaluetype", Bools);
                            AddOption(Literals.AdditionalFileMetadataPrefix + "NullableReferenceType", "nrt", Bools);
                            AddOption(Literals.AdditionalFileMetadataPrefix + "RepeatedAsList", "repeatedaslist", Bools);
                            AddOption(Literals.AdditionalFileMetadataPrefix + "PreserveUnknownFields", "preserveunknownfields", Bools);

                            void AddOption(string readKey, string writeKey, params string[] valid)
                            {
                                if (!userOptions.TryGetValue(readKey, out string? optionValue)) return;
                                options[writeKey] = optionValue;

                                // PBN1900: an unrecognised value is SILENTLY IGNORED downstream -
                                // every one of these parsers falls back rather than throwing, which
                                // is right for a build but means `SubTypes="seald"` does nothing and
                                // says nothing. Reported here because this is the one place that
                                // knows both the key and its accepted spellings.
                                //
                                // Only options with a CLOSED value set are checked; LangVersion,
                                // Package, ImportPaths and Services are free-form or legacy-tolerant,
                                // and guessing at those would produce false positives.
                                if (valid.Length == 0 || string.IsNullOrWhiteSpace(optionValue)) return;
                                foreach (var candidate in valid)
                                {
                                    if (string.Equals(candidate, optionValue!.Trim(),
                                        StringComparison.OrdinalIgnoreCase)) return;
                                }
                                var name = readKey.Substring(Literals.AdditionalFileMetadataPrefix.Length);
                                context.ReportDiagnostic(Diagnostic.Create(UnrecognisedOptionValue,
                                    Location.Create(schema.Value.Path, default, default),
                                    optionValue, name, string.Join(", ", valid)));
                            }
                        }

                        if (log is not null)
                        {
                            foreach (var pair in options.OrderBy(x => x.Key))
                            {
                                log($": {pair.Key}={pair.Value}");
                            }
                        }

                        var files = generator.Generate(set, options: options);
                        var root = Directory.GetCurrentDirectory();
                        foreach (var file in files)
                        {
                            // not allowed to use path qualifiers
                            // fix not unique HintName (AddSource method)
                            // like embedded resource path: xxx.xxx.xxx.generated.cs

                            // absolute path issue
                            // oh, you can specify any path, so ...
                            var fullName = Path.GetFullPath(file.Name);
                            var finalName =
                            (
                                // try to fix absolute path (if the file is in the project folder)
                                fullName.StartsWith(root) ? fullName.Substring(root.Length) :
                                // skip drive letter (windows fix)
                                fullName.IndexOf(@":\") is var lpos && lpos != -1 ? fullName.Substring(lpos + 1) :
                                // else
                                fullName
                            )
                            // normalize name
                            .Replace(Path.DirectorySeparatorChar, '.').TrimStart('.');

                            // set 'generated' file extension prefix
                            finalName = Path.ChangeExtension(finalName, $"generated{Path.GetExtension(file.Name)}");

                            log?.Invoke($"Adding: '{finalName}' ({file.Text.Length} characters) [{file.Name}]");
                            context.AddSource(finalName, SourceText.From(file.Text, Encoding.UTF8));
                        }
                    }
                    if (log is not null)
                    {
                        log($"Completed '{name}'");
                        log("");
                    }
                }
            }
            catch (Exception ex)
            {
                if (Log is null) throw;
                Log.Invoke($"Exception: '{ex.Message}' ({ex.GetType().Name})");
                Log.Invoke(ex.StackTrace);
            }
        }

        readonly struct NormalizedAdditionalText
        {
            public AdditionalText Value { get; }
            public string NormalizedPath { get; }
            public NormalizedAdditionalText(AdditionalText additionalText)
            {
                Value = additionalText;
                NormalizedPath = AdditionalFilesFileSystem.NormalizePath(additionalText.Path);
            }
        }

        private class AdditionalFilesFileSystem : IFileSystem
        {
            public static string NormalizePath(string path)
                => path?.Replace('/', '\\') ?? "";

            private readonly Action<string>? _log;
            private readonly ImmutableArray<NormalizedAdditionalText> _schemas;

            public AdditionalFilesFileSystem(Action<string>? log, ImmutableArray<NormalizedAdditionalText> schemas)
            {
                _log = log;
                _schemas = schemas;
            }

            bool IFileSystem.Exists(string path)
            {
                path = NormalizePath(path);
                var found = Find(path);
                _log?.Invoke($"Checking for '{path}': {(found is not null ? "found" : "not found")}");
                return found is not null;

            }

            private AdditionalText? Find(string path)
            {
                path = NormalizePath(path);
                foreach (var schema in _schemas)
                {
                    if (schema.NormalizedPath == path)
                        return schema.Value;
                }
                return default;
            }

            TextReader? IFileSystem.OpenText(string path)
            {
                path = NormalizePath(path);
                var content = Find(path)?.GetText()?.ToString();
                if (content is null)
                {
                    _log?.Invoke($"opening '{path}': not found");
                    return null;
                }

                _log?.Invoke($"opening '{path}': {content.Length} characters");
                return new StringReader(content);
            }
        }
    }
}
