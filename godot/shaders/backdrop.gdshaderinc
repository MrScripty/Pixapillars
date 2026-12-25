// The camera can see a plain color where the light comes from something else.
// The engine must be given a sky for that: bounced light takes its light from
// what is behind the scene, and with a plain background it would be that color.
uniform bool is_hidden = true;
uniform vec3 backdrop : source_color = vec3(0.4);

vec3 behind(vec3 light, bool for_light) {
	return is_hidden && !for_light ? backdrop : light;
}
