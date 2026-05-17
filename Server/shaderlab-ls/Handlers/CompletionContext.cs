namespace ShaderlabLS.Handlers;

/// <summary>
/// Completion context detected at the cursor position.
/// Determines which completion candidates are relevant.
/// </summary>
public enum CompletionContext
{
    /// <summary>Cursor is after "#pragma " — show pragma directives only.</summary>
    PragmaLine,

    /// <summary>Cursor is after "#include " — show include paths.</summary>
    IncludeLine,

    /// <summary>Cursor is inside a Properties { ... } block — show property types.</summary>
    PropertiesBlock,

    /// <summary>Cursor is after "xxx." — show member access of xxx.</summary>
    MemberAccess,

    /// <summary>Default context — show all relevant completions.</summary>
    General
}