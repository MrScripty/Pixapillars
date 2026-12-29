shader_type canvas_item;
render_mode blend_mix;

// Adds a drawn frame to the ones before with a given weight, without the bleed around it.
uniform float weight = 1.0;
uniform int bleed = 0;
// A reflection can be thousands of times as bright as white for a moment. That much would leave single white dots in the average.
const float CAP = 32.0;

void fragment() {
	// It can be infinite, and infinity times zero would spoil the pixel for good.
	vec3 light = min(texelFetch(TEXTURE, ivec2(FRAGCOORD.xy) + ivec2(bleed), 0).rgb, vec3(65504.0));
	COLOR = vec4(light * min(1.0, CAP / max(0.001, max(light.r, max(light.g, light.b)))), weight);
}
