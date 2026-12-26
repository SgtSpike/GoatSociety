shader_type spatial;
#include "res://shaders/parts.gdshaderinc"
uniform vec4 teams[8] : source_color;
uniform float arm = 0.0;     // 1 = weapon part is a catapult arm
varying flat float v_team;
varying flat float v_flash;

// INSTANCE_CUSTOM: x walk phase, y walk amount, z swing progress (1 = resting), w team + hit flash fraction
void vertex() {
	int p = int(round(UV2.x * 16.0));
	float ph = INSTANCE_CUSTOM.x, amp = INSTANCE_CUSTOM.y, sw = INSTANCE_CUSTOM.z;
	v_team = floor(INSTANCE_CUSTOM.w); v_flash = fract(INSTANCE_CUSTOM.w);
	float id = float(INSTANCE_ID) * 1.7;
	float hit = sin(clamp(sw, 0.0, 1.0) * PI);
	float idle = (1.0 - amp);
	vec3 piv = pivots[p]; vec3 v = VERTEX - piv; vec3 n = NORMAL;
	float ax = 0.0, az = 0.0, ay = 0.0; vec3 off = vec3(0.0);
	if (p == 2 || p == 5) ax = sin(ph) * amp * 0.75;
	else if (p == 3 || p == 4) ax = -sin(ph) * amp * 0.75;
	else if (p == 1) { ax = sin(ph * 2.0) * amp * 0.07 + sin(TIME * 1.6 + id) * 0.05 * idle - hit * 0.55; ay = sin(TIME * 0.7 + id * 2.0) * 0.16 * idle; }
	else if (p == 6) ay = sin(TIME * 5.0 + id) * 0.35;
	else if (p == 8) az = -(abs(sin(ph * 1.5)) * amp * 0.9 + hit * 0.9);
	else if (p == 9) az = abs(sin(ph * 1.5)) * amp * 0.9 + hit * 0.9;
	else if (p == 7) {
		if (arm > 0.5) ax = -hit * 1.5;
		else { ax = hit * 0.30; off.z = -hit * 0.30; }
	}
	v = rot_z(rot_y(rot_x(v, ax), ay), az); n = rot_z(rot_y(rot_x(n, ax), ay), az);
	v += piv + off;
	// The whole body bounces with the stride, breathes when still and lunges into each blow.
	if (p < 2 || p > 5) v.y += abs(sin(ph)) * amp * 0.05 + sin(TIME * 2.2 + id) * 0.006 * idle;
	if (arm < 0.5) v.z -= hit * 0.10;
	VERTEX = v; NORMAL = n;
}

void fragment() {
	vec3 team = teams[int(v_team)].rgb;
	ALBEDO = mix(team, COLOR.rgb, step(0.5, COLOR.a));
	ROUGHNESS = UV.x; METALLIC = UV.y * 0.8;
	float rim = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 3.0);
	EMISSION = ALBEDO * rim * 0.22 + vec3(1.0, 0.45, 0.3) * v_flash * 0.9;
}
