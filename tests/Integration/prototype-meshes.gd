extends SceneTree

const Sculpt := preload("res://games/prototype/sculpted_meshes.gd")
const KINDS := ["ship", "bird", "bee", "leaf", "bot"]

func _init() -> void:
	if not OS.is_debug_build():
		quit(1)
		return
	assert(Sculpt.make("unknown") == null)
	var seen := {}
	for kind in KINDS:
		var mesh := Sculpt.make(kind)
		_check_surface(mesh)
		var signature := hash(mesh.surface_get_arrays(0)[Mesh.ARRAY_VERTEX])
		assert(not seen.has(signature))
		seen[signature] = true
		# Exercise the exact custom path, including JSON's floating-point numbers.
		var source: Array = JSON.parse_string(JSON.stringify(Sculpt._DATA[kind]))
		var custom := Sculpt.using_data(source[0], source[1])
		assert(custom.get_faces() == mesh.get_faces())
	if "--baked" in OS.get_cmdline_user_args():
		for kind in KINDS:
			_baked(kind)
		assert(_baked("seed") != _baked("ship"), "Seeds must affect the sculpt")
		assert(_baked("style") != _baked("ship"), "Styles must affect the sculpt")
		_baked("natural")
	print("PROTOTYPE_MESHES_PASS")
	quit()

func _baked(name: String) -> PackedVector3Array:
	var raw := FileAccess.get_file_as_string("res://" + name + ".json")
	assert(raw.length() < 8192)
	var data: Dictionary = JSON.parse_string(raw)
	assert(data.size() == 2 and data.vertices.size() <= 384 * 3)
	var mesh := Sculpt.using_data(data.vertices, data.indices)
	_check_surface(mesh)
	return mesh.get_faces()

func _check_surface(mesh: ArrayMesh) -> void:
	assert(mesh.get_surface_count() == 1 and mesh.surface_get_material(0) == null)
	var arrays := mesh.surface_get_arrays(0)
	var vertices: PackedVector3Array = arrays[Mesh.ARRAY_VERTEX]
	var normals: PackedVector3Array = arrays[Mesh.ARRAY_NORMAL]
	assert(vertices.size() % 3 == 0 and vertices.size() <= 192 * 3)
	assert(vertices.size() == normals.size() and vertices.size() >= 12)
	var bounds := mesh.get_aabb()
	assert(bounds.size.x > 0.8 and bounds.size.y > 0.7 and bounds.size.z > 0.12)
	var volume := 0.0
	var sides := {}
	for i in range(0, vertices.size(), 3):
		var a := vertices[i]
		var b := vertices[i + 1]
		var c := vertices[i + 2]
		# Godot's front face is clockwise, so this cross product points out.
		var area := (c - a).cross(b - a)
		assert(area.length_squared() > 0.000000000001)
		volume += area.dot(a) / 6.0
		for j in 3:
			var p := vertices[i + j]
			var q := vertices[i + (j + 1) % 3]
			assert(p.is_finite() and p.abs()[p.abs().max_axis_index()] <= 0.501)
			assert(normals[i + j].dot(area.normalized()) > 0.999)
			assert(not sides.has([p, q]), "Repeated directed edge")
			sides[[p, q]] = true
	assert(volume > 0.005)
	for edge in sides:
		assert(sides.has([edge[1], edge[0]]), "Unclosed shell")
