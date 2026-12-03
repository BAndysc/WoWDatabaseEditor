using System;
using System.IO;
using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using WDE.PacketViewer.Filtering.Antlr;
using WDE.PacketViewer.ViewModels;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Filtering
{
    public class FilterSyntaxException : Exception
    {
        public FilterSyntaxException(string message) : base(message) { }
    }

    public class DatabaseExpressionEvaluator
    {
        private readonly IPacketViewModelStore store;
        private SyntaxLexer lexer;
        private CommonTokenStream tokens;
        private SyntaxParser parser;
        private ExpressionVisitor visitor;
        private ExpressionTree.ITreeNode root;
        
        public DatabaseExpressionEvaluator(string expression, UniversalGuid playerGuid, IPacketViewModelStore store)
        {
            this.store = store;
            lexer = new SyntaxLexer(new AntlrInputStream(expression));
            tokens = new CommonTokenStream(lexer);
            parser = new SyntaxParser(tokens);
            parser.BuildParseTree = true;
            // syntax errors used to be swallowed: an invalid filter ("opcode == 'X'" without "packet.") became a
            // partial tree and failed later with "Object reference not set to an instance of an object"
            lexer.RemoveErrorListeners();
            lexer.AddErrorListener(new ThrowingLexerErrorListener());
            parser.RemoveErrorListeners();
            parser.AddErrorListener(new ThrowingErrorListener());

            visitor = new ExpressionVisitor(new IsPacketSpecificPlayerProcessor(playerGuid), store);
            var tree = parser.expr();
            if (parser.CurrentToken.Type != TokenConstants.EOF)
                throw new FilterSyntaxException($"Invalid filter: unexpected '{parser.CurrentToken.Text}' at position {parser.CurrentToken.Column + 1}");
            root = new ExpressionTree.TreeBuilder().Visit(tree);
        }

        private const string FieldsHint = "Fields: packet.opcode, packet.id, packet.original_id, packet.entry, packet.text";

        private class ThrowingErrorListener : IAntlrErrorListener<IToken>
        {
            public void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line,
                int charPositionInLine, string msg, RecognitionException e)
            {
                throw new FilterSyntaxException($"Invalid filter at position {charPositionInLine + 1}: {msg}. {FieldsHint}");
            }
        }

        private class ThrowingLexerErrorListener : IAntlrErrorListener<int>
        {
            public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line,
                int charPositionInLine, string msg, RecognitionException e)
            {
                throw new FilterSyntaxException($"Invalid filter at position {charPositionInLine + 1}: {msg}");
            }
        }

        public FilterOutput Evaluate(PacketViewModel entity)
        {
            visitor.SetContext(entity);
            return visitor.Visit(root);
        }
    }
}