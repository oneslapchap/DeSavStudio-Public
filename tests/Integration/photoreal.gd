extends SceneTree

const View := preload("res://games/prototype/view.gd")
const Round := preload("res://games/prototype/round.gd")
const SPEC := {"seed": 4717, "edition": 1, "dimension": "3d", "platform":"desktop",
	"design": {"mechanic": "race", "theme": "reef", "twist":"calm", "avatar":"bot", "pace":3,
		"weather":"clear", "artStyle":"natural", "visualDetail":5, "complexity":4,
		"target":6, "accent":"#ef6733", "features":["rewind","highlights","vehicles","liquid","inventory"],
		"activities":["run","sail","swim","gather","fight","fly"]}}
var render := false

func _init() -> void:
	render = "--render" in OS.get_cmdline_user_args()
	_run.call_deferred()

func _run() -> void:
	for kind in ["race","sail","city","expedition","harvest","duel","workshop","glide","switch","orbit"]:
		var spec := SPEC.duplicate(true)
		spec.design.mechanic = kind
		var before := await _frame(spec)
		if kind == "sail":
			var basic := spec.duplicate(true)
			basic.design.artStyle = "stylized"
			basic.design.erase("visualDetail")
			await _frame(basic)
			basic.design.visualDetail = 5
			await _frame(basic)
		spec.photorealistic = true
		var after := await _frame(spec)
		if render:
			var changed := 0
			var dark := 0
			var clipped := 0
			for y in range(0,640,4):
				for x in range(0,900,4):
					var a := before.get_pixel(x,y)
					var b := after.get_pixel(x,y)
					if maxf(absf(a.r-b.r),maxf(absf(a.g-b.g),absf(a.b-b.b))) >= .04:
						changed += 1
					if b.get_luminance() < .02:
						dark += 1
					if b.get_luminance() > .98:
						clipped += 1
			print("PHOTO_FRAME ",kind," changed=",changed," black=",dark," white=",clipped," of 36000")
			assert(changed > (100 if kind=="orbit" else 1800) and dark<10500 and clipped<9000)
		if kind != "orbit":
			spec.platform = "web"
			await _frame(spec)
	print("PHOTOREAL_PASS")
	quit()

func _frame(spec: Dictionary) -> Image:
	var viewport := SubViewport.new()
	viewport.size = Vector2i(900,640)
	viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	root.add_child(viewport)
	var scene := View.new()
	viewport.add_child(scene)
	scene.setup(spec)
	var game := Round.new(spec)
	game.begin()
	var original := game.avatar
	var real: bool = spec.get("photorealistic",false)
	var web: bool = spec.platform=="web"
	if scene.perspective:
		var photo := scene.perspective.surface
		if real:
			assert(photo and photo._tile and photo._tile.get_width()==128)
			assert(photo._env.tonemap_mode == Environment.TONE_MAPPER_FILMIC)
			assert(not web or not photo._sky)
		if not spec.design.has("visualDetail") and not real:
			assert(not photo)
		if spec.design.has("visualDetail") and spec.design.mechanic in ["sail","glide","harvest","city","expedition"]:
			assert(photo and not photo._water.is_empty())
		if photo:
			scene._set_detail(0)
			for water in photo._water:
				assert(0.<water.get_shader_parameter("water_detail") and water.get_shader_parameter("water_detail") <= .36)
			scene._set_detail(2)
			for water in photo._water:
				assert(web or water.get_shader_parameter("water_detail")>.4)
			for material in photo._finishes:
				assert(material.get_shader_parameter("relief").z==(0. if web else 1.))
		scene.perspective.present(game,.016,scene.detail)
	else:
		scene.refresh(game,false)
		assert((scene.model._tile != null)==real)
	assert(game.avatar==original and game.time==0.)
	var frame := Image.new()
	if render:
		for i in 3:
			await RenderingServer.frame_post_draw
		frame = viewport.get_texture().get_image()
		var output := OS.get_environment("DESAV_REALISM_OUTPUT")
		if not web and not output.is_empty() and spec.design.artStyle=="natural":
			var name := str(spec.design.mechanic)+("-after.png" if real else "-before.png")
			assert(frame.save_png(output.path_join(name)) == OK)
	viewport.queue_free()
	await process_frame
	return frame
