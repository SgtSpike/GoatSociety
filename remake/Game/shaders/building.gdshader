shader_type spatial;
#include "res://shaders/parts.gdshaderinc"
instance uniform vec4 team_col : source_color = vec4(0.5, 0.5, 0.5, 1.0);
instance uniform float build = 1.0;      // construction progress
instance uniform float damage = 0.0;     // 0 = intact, 1 = nearly gone
uniform float height = 3.0;
varying vec3 v_world; varying float v_h;

void vertex() {
	int p = int(round(UV2.x * 16.0));
	if (p == 11) { vec3 piv = pivots[p]; VERTEX = rot_z(VERTEX - piv, TIME * 5.0) + piv; NORMAL = rot_z(NORMAL, TIME * 5.0); }
	v_h = VERTEX.y / height;
	v_world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

float hash(vec3 p) { p = fract(p * 0.3183 + 0.1); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }

void fragment() {
	if (build < 0.999) {
		float edge = build * 1.08 - v_h;
		if (edge < 0.0) discard;
		EMISSION = vec3(1.0, 0.75, 0.3) * smoothstep(0.05, 0.0, edge) * 0.8;
	}
	vec3 c = mix(team_col.rgb, COLOR.rgb, step(0.5, COLOR.a));
	float soot = step(1.0 - damage * 0.65, hash(floor(v_world * 5.0)));
	c = mix(c, c * 0.25, soot);
	float f = texture(fog_tex, v_world.xz / map_size).r;
	ALBEDO = c * f; ROUGHNESS = UV.x; METALLIC = UV.y * 0.8 * f; SPECULAR = 0.4 * f;
}
