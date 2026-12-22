struct Payload { float value; };
float Shade(float weight = 1.0, Payload payload = (Payload)0) { float local = weight; return local + payload.value; }
