// Shared by every model built in Art/build_models.py: UV2.x holds the body part, COLOR.a < 0.5 marks team-coloured areas.
uniform vec3 pivots[16];
uniform sampler2D fog_tex : filter_linear, repeat_disable, hint_default_white;
uniform vec2 map_size = vec2(1.0);

vec3 rot_x(vec3 v, float a) { float s = sin(a), c = cos(a); return vec3(v.x, v.y * c - v.z * s, v.y * s + v.z * c); }
vec3 rot_y(vec3 v, float a) { float s = sin(a), c = cos(a); return vec3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c); }
vec3 rot_z(vec3 v, float a) { float s = sin(a), c = cos(a); return vec3(v.x * c - v.y * s, v.x * s + v.y * c, v.z); }
