shader_type spatial;
render_mode cull_disabled, depth_draw_always, specular_schlick_ggx;

// Low-poly sea: gentle ripples plus one travelling crest (the wave that eats
// your loose tiles). The gameplay sets wave_front_z and water_level each frame.

uniform vec3 shallow_color : source_color = vec3(0.12, 0.62, 0.70);
uniform vec3 deep_color : source_color = vec3(0.02, 0.20, 0.38);
uniform vec3 foam_color : source_color = vec3(0.92, 0.97, 1.0);
uniform float wave_front_z = -100.0;
uniform float wave_height = 0.7;
uniform float wave_width = 2.2;
uniform float water_level = 0.0;
uniform float storm = 0.0;
uniform float deep_distance = 30.0;

varying float v_crest;
varying float v_depth;

float ripple(vec2 p, float t) {
	float h = sin(p.x * 1.3 + t * 1.1) * 0.05;
	h += sin(p.y * 1.7 - t * 0.9) * 0.05;
	h += sin((p.x + p.y) * 0.8 + t * 0.6) * 0.04;
	h += sin((p.x * 0.5 - p.y) * 2.3 + t * 1.7) * 0.02;
	return h;
}

float height_at(vec2 xz, float t) {
	float h = ripple(xz, t) * (1.0 + storm * 2.5);
	float d = xz.y - wave_front_z;
	float crest = exp(-(d * d) / (wave_width * wave_width)) * wave_height * (1.0 + storm * 0.6);
	return h + crest;
}

void vertex() {
	vec3 world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	float t = TIME;
	float h = height_at(world.xz, t);
	float d = world.z - wave_front_z;
	v_crest = exp(-(d * d) / (wave_width * wave_width));
	v_depth = clamp(world.z / deep_distance, 0.0, 1.0);

	// Finite-difference normal so the ripples catch the light.
	float e = 0.35;
	float hx = height_at(world.xz + vec2(e, 0.0), t);
	float hz = height_at(world.xz + vec2(0.0, e), t);
	vec3 n = normalize(vec3(h - hx, e, h - hz));
	NORMAL = n;

	VERTEX.y += h + water_level;
}

void fragment() {
	float fres = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 3.0);
	vec3 col = mix(shallow_color, deep_color, v_depth);
	col = mix(col, foam_color, clamp(v_crest * 0.9, 0.0, 1.0));
	col = mix(col, vec3(0.55, 0.6, 0.65), storm * 0.5);
	ALBEDO = mix(col, vec3(0.85, 0.92, 1.0), fres * 0.35);
	ROUGHNESS = 0.12;
	METALLIC = 0.0;
	SPECULAR = 0.6;
	ALPHA = 0.88;
}
