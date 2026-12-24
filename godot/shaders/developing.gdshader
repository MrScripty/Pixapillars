shader_type canvas_item;

// The tile of the image being made: paper under a safelight, with soft shapes
// that sharpen as the estimated time passes.
uniform vec2 size = vec2(100.0);
uniform float radius = 8.0;
uniform float progress : hint_range(0.0, 1.0) = 0.0;
uniform float clock = 0.0;
uniform float seed = 0.0;
uniform vec3 safelight = vec3(1.0, 0.7, 0.14);

float corner_distance(vec2 point, vec2 half_size, float r) {
	vec2 q = abs(point) - half_size + r;
	return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - r;
}

float hash(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

float value_noise(vec2 p) {
	vec2 cell = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(
		mix(hash(cell), hash(cell + vec2(1.0, 0.0)), f.x),
		mix(hash(cell + vec2(0.0, 1.0)), hash(cell + vec2(1.0, 1.0)), f.x), f.y);
}

void fragment() {
	float distance_out = corner_distance((UV - 0.5) * size, size * 0.5, radius);
	float edge = fwidth(distance_out);
	vec2 point = UV * size / 150.0 + seed;
	float drift = clock * 0.12;
	float shapes = value_noise(point + vec2(drift, -drift * 0.6)) * 0.6
		+ value_noise(point * 2.3 - vec2(drift * 0.8, drift)) * 0.28
		+ value_noise(point * 5.1 + drift) * 0.12;
	float sharpness = mix(0.55, 0.16, progress);
	shapes = smoothstep(0.5 - sharpness, 0.5 + sharpness, shapes);
	float grain = hash(floor(UV * size) + floor(clock * 12.0)) - 0.5;
	float level = 0.17 + shapes * mix(0.16, 0.34, progress) + grain * mix(0.10, 0.03, progress);

	// Keep the lower edge dark enough for the caption.
	level *= mix(1.0, 0.55, smoothstep(0.55, 1.0, UV.y));
	COLOR = vec4(safelight * level, COLOR.a * (1.0 - smoothstep(-edge, edge, distance_out)));
}
