shader_type spatial;
uniform sampler2D splat : filter_linear, repeat_disable;     // r water, g rock, b dirt, a mud
uniform sampler2D fog_tex : filter_linear, repeat_disable;
uniform sampler2D noise : filter_linear_mipmap, repeat_enable;
uniform vec2 map_size; uniform float margin;
varying vec3 w;
void vertex() { w = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }
void fragment() {
	vec2 p = w.xz;
	float n1 = texture(noise, p * 0.021).r, n2 = texture(noise, p * 0.11).r, n3 = texture(noise, p * 0.47).r;
	vec4 s = texture(splat, (p + margin) / (map_size + 2.0 * margin));
	vec3 grass = mix(vec3(0.115, 0.235, 0.045), vec3(0.245, 0.355, 0.075), smoothstep(0.3, 0.7, n1));
	grass = mix(grass, vec3(0.34, 0.37, 0.11), smoothstep(0.55, 0.80, n2) * 0.38) * (0.82 + 0.36 * n3);
	vec3 dirt = mix(vec3(0.27, 0.175, 0.085), vec3(0.40, 0.285, 0.15), n2) * (0.8 + 0.4 * n3);
	vec3 rock = mix(vec3(0.20, 0.195, 0.18), vec3(0.36, 0.345, 0.32), n2) * (0.75 + 0.5 * n3);
	vec3 sand = vec3(0.52, 0.42, 0.24) * (0.85 + 0.3 * n3);
	float e = (n2 - 0.5) * 0.55 + (n3 - 0.5) * 0.25;
	vec3 c = grass; float r = 0.95;
	c = mix(c, dirt, smoothstep(0.38, 0.62, s.b + e));
	c = mix(c, rock, smoothstep(0.38, 0.62, s.g + e));
	float mud = smoothstep(0.35, 0.65, s.a + e);
	c = mix(c, vec3(0.115, 0.066, 0.034) * (0.7 + 0.6 * n2), mud); r = mix(r, 0.28 + 0.4 * n3, mud);
	c = mix(c, sand, smoothstep(0.12, 0.30, s.r + e * 0.25));
	float f = texture(fog_tex, p / map_size).r;
	vec2 o = max(max(-p, p - map_size), vec2(0.0)); f *= 1.0 - smoothstep(0.0, margin, max(o.x, o.y)) * 0.85;
	ALBEDO = c * f; ROUGHNESS = r; SPECULAR = 0.25 * f;
}
