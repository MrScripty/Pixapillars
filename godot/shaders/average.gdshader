shader_type canvas_item;
render_mode blend_mix;

// Adds a drawn frame to the ones before with a given weight, without the bleed around it.
uniform float weight = 1.0;
uniform int bleed = 0;

void fragment() {
	COLOR = vec4(texelFetch(TEXTURE, ivec2(FRAGCOORD.xy) + ivec2(bleed), 0).rgb, weight);
}
