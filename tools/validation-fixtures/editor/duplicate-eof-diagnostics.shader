// P3-003: three missing close braces at EOF.
// Current result: three identical ExpectedToken diagnostics at the same EOF.
// In an unsaved editor buffer, append }}} to confirm all diagnostics clear.
Shader "DiagnosticExample"
{
    SubShader
    {
        Pass
        {
