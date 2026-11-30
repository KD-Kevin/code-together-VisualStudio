using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace CodeTogether.VisualStudio
{
    internal static class ScriptCodeEditor
    {
        internal static IWpfTextViewHost Create(IComponentModel components, string path, string text, bool editable, RemoteDocument remote = null)
        {
            var buffers = components.GetService<ITextBufferFactoryService>();
            var editors = components.GetService<ITextEditorFactoryService>();
            var extensions = components.GetService<IFileExtensionRegistryService>();
            string extension = Path.GetExtension(path);
            var fileType = extensions.GetContentTypeForExtension(extension);
            if (fileType == null && extension.Length > 1) fileType = extensions.GetContentTypeForExtension(extension.Substring(1));
            bool csharp = string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase);
            var contentType = fileType ?? (csharp ? components.GetService<IContentTypeRegistryService>().GetContentType("CSharp") : null);
            var buffer = buffers.CreateTextBuffer(text ?? "", contentType ?? buffers.TextContentType);
            if (csharp) buffer.Properties.AddProperty(typeof(TransientCSharpClassifier), true);
            if (remote != null) buffer.Properties.AddProperty(typeof(RemoteDocument), remote);
            var roles = remote != null ? editors.CreateTextViewRoleSet(PredefinedTextViewRoles.Document, PredefinedTextViewRoles.Interactive,
                PredefinedTextViewRoles.Zoomable, PredefinedTextViewRoles.Editable) :
                editable ? editors.CreateTextViewRoleSet(PredefinedTextViewRoles.Interactive, PredefinedTextViewRoles.Editable) :
                editors.CreateTextViewRoleSet(PredefinedTextViewRoles.Interactive);
            var view = editors.CreateTextView(buffer, roles);
            if (remote == null)
            {
                view.Options.SetOptionValue(DefaultTextViewOptions.WordWrapStyleId, WordWrapStyles.WordWrap);
                view.Options.SetOptionValue(DefaultTextViewHostOptions.GlyphMarginId, false);
                view.Options.SetOptionValue(DefaultTextViewHostOptions.LineNumberMarginId, false);
                view.Options.SetOptionValue(DefaultTextViewHostOptions.SelectionMarginId, false);
                view.Options.SetOptionValue(DefaultTextViewHostOptions.OutliningMarginId, false);
                view.Options.SetOptionValue(DefaultTextViewHostOptions.HorizontalScrollBarId, false);
                view.Options.SetOptionValue(DefaultTextViewHostOptions.ZoomControlId, false);
                view.Options.SetOptionValue(DefaultTextViewOptions.ViewProhibitUserInputId, !editable);
            }
            return editors.CreateTextViewHost(view, false);
        }
    }

    // Standalone C# buffers have no Roslyn project. Classify syntax with the IDE's existing Fonts and Colors entries.
    [Export(typeof(IClassifierProvider))]
    [ContentType("text")]
    [Name("Code Together standalone C#")]
    internal sealed class TransientCSharpClassifier : IClassifierProvider
    {
        [Import] internal IClassificationTypeRegistryService Types { get; set; }

        public IClassifier GetClassifier(ITextBuffer buffer) => buffer.Properties.ContainsProperty(typeof(TransientCSharpClassifier))
            ? buffer.Properties.GetOrCreateSingletonProperty(() => new Classifier(Types)) : null;

        private sealed class Classifier : IClassifier
        {
            private readonly IClassificationTypeRegistryService types;
            private ITextSnapshot snapshot;
            private bool unavailable;
            private readonly Dictionary<string, string> typeNames = new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly List<ClassificationSpan> classifications = new List<ClassificationSpan>();
            public event EventHandler<ClassificationChangedEventArgs> ClassificationChanged { add { } remove { } }

            internal Classifier(IClassificationTypeRegistryService types) { this.types = types; }

            public IList<ClassificationSpan> GetClassificationSpans(SnapshotSpan span)
            {
                if (unavailable) return Array.Empty<ClassificationSpan>();
                if (span.Snapshot != snapshot)
                {
                    try { Parse(span.Snapshot); }
                    catch (Exception error) when (error is FileNotFoundException || error is FileLoadException || error is TypeLoadException)
                    {
                        unavailable = true;
                        System.Diagnostics.Debug.WriteLine(error.Message);
                        return Array.Empty<ClassificationSpan>();
                    }
                }
                int low = 0, high = classifications.Count;
                while (low < high)
                {
                    int mid = low + (high - low) / 2;
                    if (classifications[mid].Span.End <= span.Start) low = mid + 1;
                    else high = mid;
                }
                if (low == classifications.Count || classifications[low].Span.Start >= span.End) return Array.Empty<ClassificationSpan>();
                var result = new List<ClassificationSpan>();
                for (int i = low; i < classifications.Count && classifications[i].Span.Start < span.End; i++)
                    result.Add(classifications[i]);
                return result;
            }

            private void Parse(ITextSnapshot current)
            {
                snapshot = current;
                classifications.Clear();
                var root = CSharpSyntaxTree.ParseText(current.GetText()).GetRoot();
                typeNames.Clear();
                using (var nodes = root.DescendantNodes().GetEnumerator())
                    while (nodes.MoveNext())
                    {
                        if (nodes.Current is BaseTypeDeclarationSyntax type) typeNames[type.Identifier.ValueText] = TypeStyle(type);
                        else if (nodes.Current is DelegateDeclarationSyntax declaration) typeNames[declaration.Identifier.ValueText] = "delegate name";
                    }
                using (var tokens = root.DescendantTokens().GetEnumerator())
                    while (tokens.MoveNext())
                    {
                        var token = tokens.Current;
                        AddTrivia(token.LeadingTrivia);
                        Add(token.Span, TokenStyle(token, typeNames));
                        AddTrivia(token.TrailingTrivia);
                    }
            }

            private void AddTrivia(SyntaxTriviaList trivia)
            {
                for (int i = 0; i < trivia.Count; i++)
                {
                    var item = trivia[i];
                    if (item.Kind() == SyntaxKind.SingleLineCommentTrivia || item.Kind() == SyntaxKind.MultiLineCommentTrivia ||
                        item.Kind() == SyntaxKind.SingleLineDocumentationCommentTrivia || item.Kind() == SyntaxKind.MultiLineDocumentationCommentTrivia)
                        Add(item.Span, "comment");
                    else if (item.IsDirective) Add(item.Span, "preprocessor keyword");
                    else if (item.Kind() == SyntaxKind.DisabledTextTrivia) Add(item.Span, "excluded code");
                }
            }

            private void Add(Microsoft.CodeAnalysis.Text.TextSpan span, string style)
            {
                if (style == null || span.Length == 0) return;
                var type = types.GetClassificationType(style);
                if (type != null) classifications.Add(new ClassificationSpan(new SnapshotSpan(snapshot, span.Start, span.Length), type));
            }

            private static string TypeStyle(BaseTypeDeclarationSyntax type) => type switch
            {
                InterfaceDeclarationSyntax _ => "interface name",
                StructDeclarationSyntax _ => "struct name",
                EnumDeclarationSyntax _ => "enum name",
                RecordDeclarationSyntax record => record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "struct name" : "class name",
                _ => "class name"
            };

            private static string TokenStyle(SyntaxToken token, Dictionary<string, string> typeNames)
            {
                var kind = token.Kind();
                if (SyntaxFacts.IsKeywordKind(kind)) return "keyword";
                if (kind == SyntaxKind.NumericLiteralToken) return "number";
                if (kind == SyntaxKind.CharacterLiteralToken || kind == SyntaxKind.StringLiteralToken || kind == SyntaxKind.Utf8StringLiteralToken ||
                    token.Parent is InterpolatedStringTextSyntax || token.Parent is InterpolatedStringExpressionSyntax ||
                    kind == SyntaxKind.SingleLineRawStringLiteralToken || kind == SyntaxKind.MultiLineRawStringLiteralToken ||
                    kind == SyntaxKind.Utf8SingleLineRawStringLiteralToken || kind == SyntaxKind.Utf8MultiLineRawStringLiteralToken) return "string";
                if (kind != SyntaxKind.IdentifierToken) return SyntaxFacts.IsPunctuation(kind) ? "punctuation" : null;
                switch (token.Parent)
                {
                    case BaseTypeDeclarationSyntax type: return TypeStyle(type);
                    case DelegateDeclarationSyntax _: return "delegate name";
                    case MethodDeclarationSyntax _:
                    case ConstructorDeclarationSyntax _:
                    case LocalFunctionStatementSyntax _: return "method name";
                    case PropertyDeclarationSyntax _: return "property name";
                    case ParameterSyntax _: return "parameter name";
                    case TypeParameterSyntax _: return "type parameter name";
                    case EnumMemberDeclarationSyntax _: return "enum member name";
                    case VariableDeclaratorSyntax declaration: return declaration.Parent?.Parent is FieldDeclarationSyntax ? "field name" : "local name";
                    case IdentifierNameSyntax name when name.IsVar: return "keyword";
                    case SimpleNameSyntax name:
                        if (typeNames.TryGetValue(token.ValueText, out string style)) return style;
                        if (name.Parent is InvocationExpressionSyntax || name.Parent is MemberAccessExpressionSyntax member && member.Name == name && member.Parent is InvocationExpressionSyntax)
                            return "method name";
                        if (name.Parent is ObjectCreationExpressionSyntax || name.Parent is VariableDeclarationSyntax ||
                            name.Parent is BaseTypeSyntax || name.Parent is TypeArgumentListSyntax || name.Parent is ParameterSyntax)
                            return "class name";
                        break;
                }
                return null;
            }
        }
    }
}

