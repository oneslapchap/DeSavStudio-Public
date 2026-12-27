extends SceneTree

const Ship := preload("res://games/prototype/voyager.gd")

var triangles := 0
var batches := 0
var bounds := AABB()
var canvas_count := 0


func _initialize() -> void:
	_run.call_deferred()


func _check_canvas(points: PackedVector3Array, cuts: PackedVector2Array,
		panels: PackedVector2Array) -> void:
	# The generated normal divides by panel height or streamer length. Check
	# these inputs plus clearance from the mast under a full gust. The envelope
	# bounds simultaneous maximum pressure and ripples across the entire panel.
	for i in points.size():
		var uv := cuts[i]
		assert(uv.is_finite() and uv == uv.clamp(Vector2.ZERO,Vector2.ONE))
		if panels[i].x != 4:
			assert(panels[i].y > 0.0)
		if panels[i].x < 4:
			var gust := .85 * sin(uv.y * PI)
			var folds := .103 * (uv.y + .43 * sin(uv.y * PI))
			assert(points[i].z - gust - folds > .175)


func _inspect(node: Node3D) -> void:
	if node is MeshInstance3D:
		var mesh: ArrayMesh = node.mesh
		assert(mesh != null and mesh.get_surface_count() == 1)
		batches += 1
		bounds = bounds.merge(node.global_transform * node.get_aabb())
		var arrays := mesh.surface_get_arrays(0)
		var points: PackedVector3Array = arrays[Mesh.ARRAY_VERTEX]
		var count := points.size()
		for p in points:
			assert(p.is_finite())
		if arrays[Mesh.ARRAY_INDEX] != null:
			var indices: PackedInt32Array = arrays[Mesh.ARRAY_INDEX]
			count = indices.size()
			assert(arrays[Mesh.ARRAY_TEX_UV].size() == points.size())
			assert(arrays[Mesh.ARRAY_TEX_UV2].size() == points.size())
			for i in range(0,count,3):
				var a := points[indices[i]]
				var b := points[indices[i+1]]
				var c := points[indices[i+2]]
				assert((b-a).cross(c-a).length_squared() > 0.000000000001)
			assert(mesh.surface_get_material(0) is ShaderMaterial)
			if node.name != "LanternHalos":
				_check_canvas(points,arrays[Mesh.ARRAY_TEX_UV],arrays[Mesh.ARRAY_TEX_UV2])
				canvas_count += 1
		else:
			assert(arrays[Mesh.ARRAY_COLOR].size() == count)
			assert(arrays[Mesh.ARRAY_NORMAL].size() == count)
			for normal: Vector3 in arrays[Mesh.ARRAY_NORMAL]:
				assert(normal.is_finite() and normal.length_squared() > .99)
		assert(count % 3 == 0)
		triangles += count / 3
	for child in node.get_children():
		_inspect(child)


func _run() -> void:
	var ship := Ship.new()
	root.add_child(ship)
	ship.setup(Color("f0b848"), 1024)
	ship.sail(0., Vector3.FORWARD, .5, 6.)
	_inspect(ship)
	print("Voyager geometry ", triangles, " triangles in ", batches, " surfaces, bounds ", bounds)
	assert(triangles > 15000 and triangles <= 36000 and batches <= 40)
	assert(canvas_count == 6 and bounds.position.y < -1.49 and bounds.end.y > 11.59)
	assert(bounds.position.z < -8.2 and bounds.end.z > 6.)
	assert(bounds.size.x > 7.9 and bounds.size.x < 9.5)
	var yards: Node3D = ship.get_node("MainYards")
	var flag: MeshInstance3D = ship.get_node("Streamer0")
	var geometry := flag.mesh
	var material: ShaderMaterial = geometry.surface_get_material(0)
	var original := yards.transform
	var nodes := ship.get_child_count()
	ship.setup(Color.WHITE, 0)
	for frame in 241:
		var t := frame / 120.
		var trim := absf(t-1.)
		ship.sail(t, Vector3(sin(PI * t),0.,cos(PI * t)), trim, trim*12.)
		assert(yards.transform.is_finite() and flag.transform.is_finite())
		assert(flag.mesh == geometry and ship.get_child_count() == nodes)
		var air: Vector4 = material.get_shader_parameter("air")
		assert(air.is_finite() and is_equal_approx(air.w,trim))
		if frame == 60:
			assert(yards.rotation.y < -.2)
		if frame == 180:
			assert(yards.rotation.y > .2)
	assert(yards.transform.is_equal_approx(original))
	ship.free()
	var prior_triangles := triangles
	var original_batches := batches
	for refinement in [2, 4, 6]:
		var refined := Ship.new()
		root.add_child(refined)
		refined.setup(Color("f0b848"), 1024, "", refinement)
		triangles = 0
		batches = 0
		canvas_count = 0
		_inspect(refined)
		assert(triangles > prior_triangles and batches == original_batches and canvas_count == 6)
		print("Voyager geometry level ", refinement, " · ", triangles, " triangles in ", batches, " surfaces")
		prior_triangles = triangles
		refined.free()
	print("PROTOTYPE_VOYAGER_PASS")
	quit()
