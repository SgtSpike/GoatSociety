shader_type spatial;
render_mode unshaded, depth_test_disabled, shadows_disabled, cull_disabled;
// Camera-facing health bars. INSTANCE_CUSTOM: x fill, y kind (0 own, 1 ally, 2 enemy, 3 progress), z rank, w width
varying flat vec4 v_c;
void vertex() {
	v_c = INSTANCE_CUSTOM;
	vec3 c = MODEL_MATRIX[3].xyz;
	vec3 r = INV_VIEW_MATRIX[0].xyz, u = INV_VIEW_MATRIX[1].xyz;
	POSITION = PROJECTION_MATRIX * VIEW_MATRIX * vec4(c + r * VERTEX.x * v_c.w + u * VERTEX.y * 0.11, 1.0);
}
void fragment() {
	float x = UV.x; vec3 full = v_c.y < 0.5 ? vec3(0.25, 0.85, 0.25) : v_c.y < 1.5 ? vec3(0.3, 0.65, 0.95) : v_c.y < 2.5 ? vec3(0.9, 0.22, 0.16) : vec3(1.0, 0.8, 0.25);
	if (v_c.y < 0.5) full = mix(vec3(0.9, 0.25, 0.1), full, smoothstep(0.2, 0.65, v_c.x));
	bool border = UV.y < 0.18 || UV.y > 0.82 || x < 0.02 || x > 0.98;
	vec3 c = x < v_c.x ? full * (1.15 - 0.4 * UV.y) : vec3(0.07);
	if (v_c.z > 0.5 && x < 0.07 * v_c.z && fract(x / 0.07) > 0.25) c = vec3(1.0, 0.85, 0.3);
	ALBEDO = border ? vec3(0.02) : c; ALPHA = 0.92;
}
