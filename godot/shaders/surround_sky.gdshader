shader_type sky;

// A panorama around the scene.
#include "backdrop.gdshaderinc"

uniform sampler2D panorama : source_color, filter_linear, hint_default_black;

void sky() {
	COLOR = behind(texture(panorama, SKY_COORDS).rgb, AT_CUBEMAP_PASS);
}
