shader_type spatial;
#include "res://shaders/parts.gdshaderinc"
uniform float sway = 0.0;
uniform vec4 team_col : source_color = vec4(0.6, 0.55, 0.4, 1.0);
varying vec3 v_world;
void vertex() {
	vec3 w = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	float g = sin(TIME * 1.4 + w.x * 0.5 + w.z * 0.35) + 0.5 * sin(TIME * 2.7 + w.x * 1.1);
	VERTEX.xz += vec2(g, g * 0.6) * sway * VERTEX.y * VERTEX.y;
	v_world = w;
}
void fragment() {
	float f = texture(fog_tex, v_world.xz / map_size).r;
	ALBEDO = mix(team_col.rgb, COLOR.rgb, step(0.5, COLOR.a)) * f; ROUGHNESS = UV.x; METALLIC = UV.y * 0.8 * f; SPECULAR = 0.3 * f;
}
