#nullable enable
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using ProtoBuf.BuildTools.Analyzers;
using ProtoBuf.BuildTools.Internal;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ProtoBuf.CodeFixes
{
    /// <summary>
    /// Fixes PBN0029, a nullable member whose initializer turns a null into a value on
    /// deserialize, by removing the initializer - and a <c>[DefaultValue]</c> with it, which would
    /// otherwise stop its own value being written, so that it came back null instead. Where a
    /// callback already resets the member, the <c>[DefaultValue]</c> is all there is to remove.
    /// </summary>
    /// <remarks>
    /// The other remedy - resetting the member to null in a <c>[ProtoBeforeDeserialization]</c>
    /// callback, which keeps the initializer for instances built in code - is left to the author:
    /// it means finding or naming a method, and in a hierarchy it only works on the root.
    /// </remarks>
    [ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(NullableMemberInitializedCodeFixProvider)), Shared]
    public class NullableMemberInitializedCodeFixProvider : CodeFixProvider
    {
        internal const string RemoveInitializerKey = "NullableMemberInitialized.RemoveInitializer";
        internal const string RemoveDeclaredDefaultKey = "NullableMemberInitialized.RemoveDeclaredDefault";

        /// <inheritdoc/>
        public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(DataContractAnalyzer.NullableMemberInitialized.Id);

        /// <inheritdoc/>
        public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

        /// <inheritdoc/>
        public override async Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
            var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
            if (root is null || model is null) return;

            foreach (var diagnostic in context.Diagnostics)
            {
                // the diagnostic sits on the member's name: a property, or a field's declarator
                var token = root.FindToken(diagnostic.Location.SourceSpan.Start);
                var declaration = token.Parent;
                if (declaration is not (PropertyDeclarationSyntax { Initializer: not null } or VariableDeclaratorSyntax { Initializer: not null })) continue;

                AttributeSyntax? declaredDefault = null;
                if (diagnostic.Properties.TryGetValue(DataContractContext.NullableMemberDeclaredDefaultKey, out var flag) && flag == "true")
                {
                    // on the property this one overrides; removing the initializer alone would lose the default
                    declaredDefault = FindDefaultValue(declaration, model, context.CancellationToken);
                    if (declaredDefault is null) continue;
                }

                bool isReset = diagnostic.Properties.TryGetValue(DataContractContext.NullableMemberResetKey, out flag) && flag == "true";
                context.RegisterCodeFix(CodeAction.Create(
                    title: declaredDefault is null ? $"Remove the initializer from '{token.ValueText}'"
                        : isReset ? $"Remove [DefaultValue] from '{token.ValueText}'"
                        : $"Remove the initializer and [DefaultValue] from '{token.ValueText}'",
                    createChangedDocument: cancellationToken => RemoveAsync(context.Document, declaration, declaredDefault, keepInitializer: isReset, cancellationToken),
                    equivalenceKey: isReset ? RemoveDeclaredDefaultKey : RemoveInitializerKey), diagnostic);
            }
        }

        // the attribute goes first, so that the declaration it sits in is replaced with it removed;
        // an attribute alone in its list takes the list with it - and, where that list opens the
        // declaration, the doc comment above it, which has to be put back on whatever comes next
        private static async Task<Document> RemoveAsync(Document document, SyntaxNode declaration, AttributeSyntax? declaredDefault, bool keepInitializer, CancellationToken cancellationToken)
        {
            var editor = await DocumentEditor.CreateAsync(document, cancellationToken).ConfigureAwait(false);
            if (declaredDefault is not null) editor.RemoveNode(declaredDefault);
            if (!keepInitializer) editor.ReplaceNode(declaration, (current, _) => NonNullableMemberCodeFixProvider.WithoutInitializer(current));
            if (declaredDefault?.Parent is AttributeListSyntax { Attributes.Count: 1, Parent: { } member } list
                && list.SpanStart == member.SpanStart)
            {
                // up to the indentation, which what comes next has of its own
                var leading = member.GetLeadingTrivia().AddRange(
                    list.GetLastToken().GetNextToken().LeadingTrivia.SkipWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia)));
                editor.ReplaceNode(member, (current, _) => current.WithLeadingTrivia(leading));
            }
            return editor.GetChangedDocument();
        }

        // resolved through the semantic model, as the analyzer does, so an alias or a full name is
        // found as readily as `DefaultValue`
        private static AttributeSyntax? FindDefaultValue(SyntaxNode declaration, SemanticModel model, CancellationToken cancellationToken)
        {
            var lists = declaration switch
            {
                PropertyDeclarationSyntax property => property.AttributeLists,
                VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax field } => field.AttributeLists,
                _ => default,
            };
            return lists.SelectMany(list => list.Attributes).FirstOrDefault(attrib
                => model.GetSymbolInfo(attrib, cancellationToken).Symbol?.ContainingType is { Name: nameof(DefaultValueAttribute) } type
                    && type.InNamespace(nameof(System), nameof(System.ComponentModel)));
        }
    }
}
