shader_type canvas_item;

// A color wheel for grading: grey in the middle, red to the right, green up left, blue down left.
uniform float hover = 0.0;

vec3 hue(float turn) {
	return clamp(abs(fract(turn + vec3(0.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0, 0.0, 1.0);
}

void fragment() {
	vec2 at = (UV - 0.5) * 2.0;
	float far = length(at);
	float edge = fwidth(far);
	vec3 color = hue(atan(-at.y, at.x) / TAU);
	vec3 inside = mix(vec3(0.2), mix(vec3(0.25), color, 0.55), smoothstep(0.0, 1.0, far) * (0.55 + hover * 0.2));
	float rim = smoothstep(0.93 - edge, 0.93 + edge, far);
	COLOR = vec4(mix(inside, mix(vec3(0.3), color, 0.75), rim), 1.0 - smoothstep(1.0 - edge * 1.5, 1.0, far));
}
