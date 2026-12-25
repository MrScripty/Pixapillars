shader_type canvas_item;

// A photo tile: rounded corners, hover light, selection ring, and the
// "develop" reveal a new image plays once.
uniform sampler2D photo : source_color, filter_linear_mipmap, repeat_disable;
uniform vec2 crop = vec2(1.0); // the centred part of the photo to show
uniform vec2 size = vec2(100.0);
uniform float radius = 8.0;
uniform float loaded : hint_range(0.0, 1.0) = 0.0;
uniform float develop : hint_range(0.0, 1.0) = 1.0;
uniform float hover : hint_range(0.0, 1.0) = 0.0;
uniform float ring : hint_range(0.0, 1.0) = 0.0;
uniform vec3 paper = vec3(0.22);
uniform vec3 safelight = vec3(1.0, 0.7, 0.14);

float corner_distance(vec2 point, vec2 half_size, float r) {
	vec2 q = abs(point) - half_size + r;
	return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - r;
}

void fragment() {
	float distance_out = corner_distance((UV - 0.5) * size, size * 0.5, radius);
	float edge = fwidth(distance_out);
	vec3 image = texture(photo, (UV - 0.5) * crop + 0.5).rgb;
	float light = dot(image, vec3(0.299, 0.587, 0.114));

	// Shadows come up first, still under the safelight; colour arrives last.
	float shown = smoothstep(light * 0.55, light * 0.55 + 0.4, develop);
	vec3 under_safelight = safelight * mix(0.12, 1.0, light);
	vec3 developed = mix(safelight * 0.3, under_safelight, shown);
	developed = mix(developed, image, smoothstep(0.5, 1.0, develop));

	vec3 color = mix(paper, developed, loaded);
	color += hover * 0.05;
	color = mix(color, safelight, ring * smoothstep(-3.0 - edge, -3.0 + edge, distance_out));
	COLOR = vec4(color, COLOR.a * (1.0 - smoothstep(-edge, edge, distance_out)));
}
