Shader "Synthetic/ScopeIsolation" {
SubShader {
Pass {
HLSLPROGRAM
float shared;
float Probe(float p) { float local = p; { float p = local; local = p; } return local + shared; }
ENDHLSL
}
Pass {
HLSLPROGRAM
float shared;
float Probe(float p) { float local = p; return local + shared; }
ENDHLSL
}
}
}
