using System;

namespace ShaderLab.Preprocessing
{
    public enum InitialMacroState { DefinedOne, Undefined }

    /// <summary>A nonphysical initial assumption, recorded in the ordinary macro history.</summary>
    public sealed class InitialMacroSeed
    {
        public InitialMacroSeed(string name, InitialMacroState state)
        {
            if (!MacroEnvironment.Identifier(name)) { throw new ArgumentException("Invalid macro name.", nameof(name)); }
            if (state != InitialMacroState.DefinedOne && state != InitialMacroState.Undefined) { throw new ArgumentOutOfRangeException(nameof(state)); }
            Name = name; State = state;
        }
        public InitialMacroSeed(string name, int value) : this(name, InitialMacroState.DefinedOne)
        {
            if (value < 0) { throw new ArgumentOutOfRangeException(nameof(value)); }
            Value = value;
        }
        public int Value { get; } = 1;
        public string Name { get; }
        public InitialMacroState State { get; }
        internal MacroDefinition Definition() => new MacroDefinition(MacroToken.Initial(Name), new[] { MacroToken.Initial(Value.ToString(System.Globalization.CultureInfo.InvariantCulture)) });
        public void Apply(MacroEnvironment environment)
        {
            if (State == InitialMacroState.Undefined) { environment.Undefine(Name); }
            else { environment.Define(Definition()); }
        }
    }
}
