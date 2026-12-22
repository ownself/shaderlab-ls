namespace ShaderLab.Syntax
{
    public enum SyntaxKind
    {
        BadToken, EndOfFileToken, EmbeddedCodeToken, IdentifierToken, KeywordToken, NumberToken, StringToken,
        OpenBraceToken, CloseBraceToken, OpenParenToken, CloseParenToken,
        OpenBracketToken, CloseBracketToken, CommaToken, DotToken, ColonToken,
        SemicolonToken, EqualsToken, PlusToken, MinusToken, StarToken, SlashToken,
        PercentToken, LessToken, GreaterToken, BangToken, AmpersandToken,
        PipeToken, CaretToken, TildeToken, QuestionToken, HashToken
    }

    public enum TriviaKind { Whitespace, EndOfLine, LineComment, BlockComment }
    public enum DiagnosticSeverity { Warning, Error }
    public enum DiagnosticCode { UnexpectedCharacter, UnterminatedString, UnterminatedComment, InvalidEscape, InvalidNumber, ExpectedToken, UnexpectedSyntax, UnsupportedSyntax, NestingLimit, UnterminatedProgram, MismatchedProgramEnd }
}
