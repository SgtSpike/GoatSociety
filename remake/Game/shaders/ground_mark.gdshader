shader_type spatial;
render_mode unshaded, depth_test_disabled, shadows_disabled, blend_mix, cull_disabled;
// Rings under selected units, area markers and rally points. INSTANCE_CUSTOM: rgb colour, a style (0 ring, 1 dashed ring, 2 soft disc)
uniform sampler2D depth_tex : hint_depth_texture, repeat_disable, filter_nearest;
varying flat vec4 v_c;
void vertex() { v_c = INSTANCE_CUSTOM; }
void fragment() {
	vec2 q = UV * 2.0 - 1.0; float d = length(q), a = atan(q.y, q.x);
	float w = max(fwidth(d) * 1.5, 0.05);
	float ring = smoothstep(1.0, 1.0 - w, d) * smoothstep(1.0 - w * 3.0, 1.0 - w * 2.0, d);
	if (v_c.a > 1.5) ring = smoothstep(1.0, 0.2, d) * 0.45;
	else if (v_c.a > 0.5) ring = smoothstep(1.0, 1.0 - fwidth(d) * 1.5, d) * smoothstep(1.0 - fwidth(d) * 5.5, 1.0 - fwidth(d) * 4.0, d) * 0.75 * step(0.35, fract(a * 6.3662 + TIME * 0.35)) + smoothstep(1.0, 0.3, d) * step(d, 1.0) * 0.10;
	// Marks ignore small bumps in the ground but still pass behind buildings and trees.
	vec4 v = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, texture(depth_tex, SCREEN_UV).r, 1.0);
	ring *= 1.0 - smoothstep(0.35, 0.6, VERTEX.z * -1.0 - (-v.z / v.w));
	ALBEDO = v_c.rgb; ALPHA = ring * 0.9;
}
