using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using ProtoBuf.BuildTools.Analyzers;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CSharp;
using ProtoBuf.Internal.Roslyn.Extensions;

namespace ProtoBuf.CodeFixes
{
    /// <summary>
    /// Implements a CodeFix on the 'BytesAppendByDefault' diagnostic (PBN0027): states OverwriteList = true, so a bytes field that occurs more than once keeps the last value
    /// </summary>
    [ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(BytesOverwriteListCodeFixProvider)), Shared]
    public class BytesOverwriteListCodeFixProvider : CodeFixProvider
    {
        const string CodeFixTitle = "Keep the last value (OverwriteList = true)";
        
        /// <inheritdoc/>
        public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(DataContractAnalyzer.BytesAppendByDefault.Id);
        /// <inheritdoc/>
        public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

        /// <inheritdoc/>
        public override async Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            // probably Roslyn does the check by itself, but lets check that there are diagnostics to investigate it
            if (!context.Diagnostics.Any()) return;

            foreach (var diagnostic in context.Diagnostics)
            {
                var diagnosticLocationSpan = diagnostic.Location.SourceSpan;
                var diagnosticTextSpan = new TextSpan(diagnosticLocationSpan.Start, diagnosticLocationSpan.Length);

                var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
                var memberAttributeSyntax = root?.FindNode(diagnosticTextSpan) as AttributeSyntax;
                if (memberAttributeSyntax is null) return;

                context.RegisterCodeFix(
                    CodeAction.Create(
                        title: CodeFixTitle,
                        createChangedSolution: 
                            cancellationToken => AddOverwriteListAsync(
                                context.Document, memberAttributeSyntax, cancellationToken),
                        equivalenceKey: nameof(BytesOverwriteListCodeFixProvider)),
                    diagnostic);
            }
        }

        private async Task<Solution> AddOverwriteListAsync(
            Document document,
            AttributeSyntax memberAttributeSyntax,
            CancellationToken cancellationToken)
        {
            var argumentList = memberAttributeSyntax.ArgumentList;
            if (argumentList is null) return document.Project.Solution;

            var oldRoot = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (oldRoot is null) return document.Project.Solution;

            var nameEqualsSyntax = SyntaxFactory.NameEquals(nameof(ProtoMemberAttribute.OverwriteList));
            var searchedSyntax = argumentList.Arguments.FirstOrDefault(x => x.NameEquals.EqualsByIdentifierText(nameEqualsSyntax));

            SyntaxNode newRoot;
            if (searchedSyntax is null)
            {
                var updatedArgumentList = argumentList.AddArguments(
                    BuildOverwriteListArgumentSyntax()
                );
                newRoot = oldRoot.ReplaceNode(argumentList, updatedArgumentList);    
            }
            else
            {
                var newAssignmentSyntax = BuildOverwriteListArgumentSyntax();
                newRoot = oldRoot.ReplaceNode(searchedSyntax, newAssignmentSyntax);
            }
            
            document = document.WithSyntaxRoot(newRoot);
            return document.Project.Solution;

            AttributeArgumentSyntax BuildOverwriteListArgumentSyntax()
                => SyntaxFactory.AttributeArgument(
                    nameEqualsSyntax,
                    default,
                    SyntaxFactory.ParseExpression("true")
                );
        }
    }
}
