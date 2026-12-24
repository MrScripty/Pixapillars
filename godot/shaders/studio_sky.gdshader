shader_type sky;

// What shiny things mirror in a studio: a bright ceiling, dark ground and two softboxes.
#include "backdrop.gdshaderinc"

uniform vec3 tone : source_color = vec3(1.0);

float softbox(vec3 direction, vec3 center, vec2 size) {
	vec3 side = normalize(cross(vec3(0.0, 1.0, 0.0), center));
	vec3 up = cross(center, side);
	float facing = dot(direction, center);
	vec2 at = abs(vec2(dot(direction, side), dot(direction, up)) / max(facing, 0.001)) - size;
	return facing > 0.0 ? 1.0 - smoothstep(-0.03, 0.06, max(at.x, at.y)) : 0.0;
}

void sky() {
	vec3 room = mix(vec3(0.16), vec3(0.62), smoothstep(-0.35, 0.95, EYEDIR.y)) * tone;
	float light = softbox(EYEDIR, normalize(vec3(0.9, 0.75, 0.5)), vec2(0.42, 0.55)) * 2.6;
	light += softbox(EYEDIR, normalize(vec3(-1.0, 0.45, 0.15)), vec2(0.2, 0.7)) * 1.7;
	light += softbox(EYEDIR, normalize(vec3(0.05, 1.0, -0.1)), vec2(0.5, 0.35)) * 1.2;
	COLOR = behind(room + vec3(light), AT_CUBEMAP_PASS);
}
