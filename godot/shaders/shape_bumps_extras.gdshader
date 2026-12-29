shader_type spatial;
render_mode cull_disabled;

// Only for models with holes, glass or light of their own, since these cost time.
#define EXTRAS
#define BUMPS
#include "shape.gdshaderinc"
