shader_type spatial;
render_mode blend_mix, depth_draw_always;
uniform sampler2D noise : filter_linear_mipmap, repeat_enable;
uniform sampler2D fog_tex : filter_linear, repeat_disable;
uniform sampler2D splat : filter_linear, repeat_disable;
uniform vec2 map_size; uniform float margin;
varying vec3 w;
void vertex() { w = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }
void fragment() {
	vec2 p = w.xz; float t = TIME * 0.03;
	float a = texture(noise, p * 0.09 + vec2(t, t * 0.6)).r, b = texture(noise, p * 0.13 - vec2(t * 0.8, t)).r;
	float depth = texture(splat, (p + margin) / (map_size + 2.0 * margin)).r;
	float f = texture(fog_tex, p / map_size).r;
	vec3 deep = vec3(0.015, 0.115, 0.16), shallow = vec3(0.07, 0.33, 0.34);
	vec3 c = mix(shallow, deep, smoothstep(0.45, 1.0, depth));
	float foam = smoothstep(0.06, 0.0, abs(depth - 0.42 - 0.05 * sin(TIME * 0.9 + a * 9.0))) * smoothstep(0.42, 0.62, b);
	float glint = smoothstep(0.62, 0.70, a * 0.5 + b * 0.5);
	ALBEDO = (c + foam * 0.55 + glint * 0.06) * f; ROUGHNESS = 0.10; METALLIC = 0.0; SPECULAR = 0.6 * f;
	NORMAL_MAP = vec3(0.5 + (a - 0.5) * 0.55, 0.5 + (b - 0.5) * 0.55, 1.0); NORMAL_MAP_DEPTH = 0.7;
	ALPHA = clamp(smoothstep(0.24, 0.55, depth) * 0.93 + foam * 0.4, 0.0, 1.0);
}
