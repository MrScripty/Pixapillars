shader_type sky;

// A clear sky with the main light as its sun, drawn like the engine's ProceduralSkyMaterial. That one can't be hidden from the
// camera alone, and takes its sun from the light, which moves with every sample.
#include "backdrop.gdshaderinc"

uniform vec3 top : source_color = vec3(0.4);
uniform vec3 horizon : source_color = vec3(0.6);
uniform vec3 ground : source_color = vec3(0.3);
uniform vec3 sun = vec3(0.0); // how bright, in linear light
uniform vec3 sun_direction = vec3(0.0, 1.0, 0.0);
uniform float sun_size = 0.0; // from its middle to its edge, in radians
const float SKY_CURVE = 5.0;
const float GROUND_CURVE = 30.0;
const float GLARE_EDGE = 0.997564; // the cosine of 4 degrees
const float GLARE_CURVE = 106.0625;

void sky() {
	float height = clamp(EYEDIR.y, -1.0, 1.0);
	vec3 light = height < 0.0
			? mix(ground, horizon, clamp(pow(1.0 + height, GROUND_CURVE), 0.0, 1.0))
			: mix(top, horizon, clamp(pow(1.0 - height, SKY_CURVE), 0.0, 1.0));
	if (sun != vec3(0.0) && height >= 0.0) {
		float facing = dot(sun_direction, EYEDIR);
		float edge = cos(sun_size);
		if (facing > edge) {
			light = sun;
		} else if (facing > GLARE_EDGE) {
			float away = (edge - facing) / (edge - GLARE_EDGE);
			light = mix(light, sun, clamp(pow(1.0 - away, GLARE_CURVE), 0.0, 1.0));
		}
	}
	COLOR = behind(light, AT_CUBEMAP_PASS);
}
