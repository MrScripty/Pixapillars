extends SceneTree
# Tells which of the shaders in this folder Godot doesn't accept. It says what is wrong with them by itself.


func _init() -> void:
	for file in DirAccess.get_files_at("res://"):
		if file.ends_with(".gdshader"):
			var shader := Shader.new()
			shader.code = FileAccess.get_file_as_string("res://" + file)
			print("good " if shader.get_shader_uniform_list().size() > 0 else "bad ", file)
	quit()
