# Tests

`./launcher.sh --test` runs a small console runner; any failure sets the exit code. The tests use a local fake Pumas
server and never need a GPU or the engine.

`Fixtures/served-models-0.9.0.json` is what Pumas 0.9.0 answered on `GET /v1/served-models` while serving FLUX.3 with
stable-diffusion.cpp. `served-models-jobs-0.9.0.json` is the same with a 3D, an embedding and two decision models loaded.
`mesh-events-0.9.0.sse` is the complete event stream of one real 3D model.

When the launcher finds Crispen, four more tests use it for real. Without it they aren't listed.
