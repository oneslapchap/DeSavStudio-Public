extends SceneTree

const Duel := preload("res://games/prototype/duel.gd")
const Models := preload("res://games/prototype/duel_models.gd")
const World := preload("res://games/prototype/duel_world.gd")
const SPEC := {"seed":25,"design":{"theme":"dusk","accent":"#66eaf4","weather":"clear"}}

class Trial:
	extends RefCounted
	var avatar := Vector2.ZERO
	var goal := Vector2.ZERO
	var velocity := Vector2.ZERO
	var seed_value := 25
	var target := 7
	var score := 0
	var lives := 5
	var points := 0
	var facing := 1
	var guarded := false
	var shield := false
	var hit_time := 0.
	var elapsed := 0.
	var time := 0.
	var started := false
	var won := false
	var lost := false
	var charge := 0
	const CAPACITY := 4
	var duel := Duel.new()

	func _init() -> void:
		duel.setup(self)

	func acceleration() -> Vector2:
		return Vector2.ZERO

	func drift() -> float:
		return 0.

	func precision() -> bool:
		return false

	func tempo() -> float:
		return 1.

	func _hit() -> void:
		lives -= 1
		hit_time = 1.
		lost = lives<=0

	func _collect(_at: Vector2) -> void:
		score += 1
		won = score==target


func _initialize() -> void:
	_run.call_deferred()


func _rig(actor) -> void:
	assert(actor.rig.get_bone_count()==Models.COUNT)
	for joint in Models.COUNT:
		var pose: Transform3D = actor.rig.get_bone_pose(joint)
		assert(pose.is_finite() and absf(pose.basis.determinant()-1.)<.003)
	for i in 2:
		var leg: int = Models.THIGH+6*i
		for k in [leg,leg+1,leg+3,leg+4]:
			var a: Vector3 = actor.rig.get_bone_pose(k).origin
			var b: Vector3 = actor.rig.get_bone_pose(k+1).origin
			assert(absf(a.distance_to(b)-(.451 if k<leg+2 else .351))<.002)


func _observe(world: World,game: Trial,seen: Dictionary,size: Vector2) -> void:
	var duel := game.duel
	var actor := world.hero
	var screen := Vector2(450.,320.)
	var head := (world.camera.unproject_position(actor.head_position)-size*.5)*640./size.y+screen
	var feet := (world.camera.unproject_position(actor.feet)-size*.5)*640./size.y+screen
	assert(head.x>64 and head.x<836 and head.y>97 and feet.y<538)
	assert(actor.blade.visible != actor.hammer.visible)
	if duel.swing>0.:
		seen[Duel.MOVES[duel.move]] = true
	if duel.roll>0.:
		seen["roll"] = true
	if duel.perfect>0.:
		seen["perfect"] = true
	if world.arena.sparks.visible:
		seen["spark"] = true
	if actor.arc.visible:
		seen["arc"] = true
	if actor.hammer.visible:
		seen["hammer"] = true
	_rig(actor)
	for i in 2:
		var foe := duel.foes[i]
		if foe.hp<=0:
			continue
		var enemy := world.actors[foe.archetype+1]
		assert(enemy.root.visible)
		_rig(enemy)
		if enemy.shield:
			assert(enemy.shield.visible==(foe.plates_left>0))
		if foe==duel._nearest(game):
			var p := (world.camera.unproject_position(enemy.head_position)-size*.5)*640./size.y+screen
			assert(p.x>24 and p.x<876 and p.y>65)
		if world.arena.bolts[i].visible:
			seen["bolt"] = true
		if foe.windup>0.:
			seen["warn%d" % foe.attack] = true
		if foe.phase_two:
			seen["resonance"] = true
		seen["kind%d" % foe.archetype] = true


func _play(world: World,mode: int,size: Vector2) -> void:
	var seen := {}
	var game := Trial.new()
	world.camera_mode = mode%3
	world.reduced = mode==3
	var level := mode%3
	world.present(game,0.,.016,level)
	assert(world.key.shadow_enabled==(level>0))
	var total := world.get_child_count()
	game.started = true
	var step := 1./120.
	for i in 4200:
		game.time += step
		game.elapsed += step
		game.hit_time = maxf(0.,game.hit_time-step)
		game.duel.step(game,step,game.duel.autoplay(game))
		if i%6==0:
			var before := game.avatar
			world.present(game,game.time,step*6,level)
			assert(game.avatar==before and world.get_child_count()==total)
			assert(world.camera.transform.is_finite())
			_observe(world,game,seen,size)
		if game.won or game.lost:
			break
	assert(game.won)
	for key in ["kind0","kind1","kind2","kind3","warn0","warn1","warn2","resonance",
			"Launch","Sky link","Downbeat","Counter","Crush","roll","perfect","arc","hammer","bolt","spark"]:
		assert(seen.has(key),key)
	# Reset and seek backwards without retaining spent effects or the boss.
	var restart := Trial.new()
	world.present(restart,.0,.016,2)
	assert(not world.arena.sparks.visible and not world.arena.bolts[0].visible)
	assert(not world.actors[Duel.ORRA+1].root.visible and world.hero.blade.visible)


func _clearance(world: World) -> void:
	# Seek each technique in isolation, including the recovery and both
	# directions of the roll. Even a low cut should meet the stone, not pass it.
	var trial := Trial.new()
	trial.started = true
	var hero := world.hero
	for move in 10:
		trial.duel.move = mini(move,Duel.COUNTER)
		trial.duel.weapon = Duel.HAMMER if move==Duel.CRUSH else Duel.BLADE
		for i in 41:
			var remain := 1.-i/40.
			trial.duel.swing = remain*Duel.DURATION[move] if move<8 else .0
			trial.duel.roll = remain*Duel.DODGE if move>=8 else .0
			trial.duel.roll_dir = 1. if move==8 else -1.
			hero.animate(trial,null,0.,false)
			var tool := hero.hammer if move==Duel.CRUSH else hero.blade
			var length := 1.2 if move==Duel.CRUSH else 1.458
			var edge := hero.root.transform*tool.transform*Vector3(length,0.,0.)
			assert(edge.y>.0)


func _run() -> void:
	var window := SubViewport.new()
	window.render_target_update_mode = SubViewport.UPDATE_DISABLED
	root.add_child(window)
	var world := World.new()
	window.add_child(world)
	world.setup(SPEC)
	var triangles := 0
	for actor in world.actors:
		var body: MeshInstance3D = actor.rig.get_node("ArticulatedArmor")
		var geometry := body.mesh.surface_get_arrays(0)
		var count: int = geometry[Mesh.ARRAY_VERTEX].size()
		assert(count>6000 and geometry[Mesh.ARRAY_BONES].size()==count*4)
		assert(geometry[Mesh.ARRAY_WEIGHTS].size()==count*4)
		assert(body.skin.get_bind_count()==Models.COUNT)
		triangles += count/3
	for mode in 4:
		window.size = Vector2i(1050,512) if mode%2==0 else Vector2i(854,480)
		_play(world,mode,Vector2(window.size))
	_clearance(world)
	print("Duel triangles across five suits ",triangles)
	window.free()
	print("PROTOTYPE_DUEL_WORLD_PASS")
	quit()
