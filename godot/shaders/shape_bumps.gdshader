shader_type spatial;
render_mode cull_disabled;

// Only for models with a normal map, which needs tangents that other models don't have.
#define BUMPS
#include "shape.gdshaderinc"
