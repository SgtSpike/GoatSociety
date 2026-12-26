shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_back;
uniform vec4 tint : source_color = vec4(0.4, 1.0, 0.5, 0.55);
void fragment() { ALBEDO = mix(tint.rgb, COLOR.rgb, 0.35 * step(0.5, COLOR.a)); EMISSION = tint.rgb * 0.25; ALPHA = tint.a; }
