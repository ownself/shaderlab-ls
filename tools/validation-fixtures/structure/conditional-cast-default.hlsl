struct Payload { float value; };
#if FEATURE
float Shade(Payload payload = (Payload)0) { return payload.value; }
#endif
