extends SceneTree

const Round := preload("res://games/prototype/round.gd")
const Tester := preload("res://games/prototype/playtester.gd")
const Save := preload("res://games/prototype/run_save.gd")
const Timeline := preload("res://games/prototype/timeline.gd")
const KINDS := ["stack","sling","echo","glide","switch","orbit","deflect","harvest","duel","race","sail","workshop","expedition","city"]
const SPEC := {"gameId":"world-test","seed":25,"dimension":"3d","edition":0,
	"design":{"mechanic":"race","title":"Fixture","theme":"dusk","twist":"calm","pace":3,
		"target":5,"power":"guard","rules":["battery","combo"],"saveMode":"continuous"}}

func _init() -> void:
	_run.call_deferred()

func _run() -> void:
	_ai()
	var wins := 0
	for kind in KINDS:
		for dimension in ["2d","3d"]:
			var spec := SPEC.duplicate(true)
			spec.dimension = dimension
			spec.design.mechanic = kind
			if kind == "expedition":
				spec.design.activities = ["run","swim","sail","fight","gather"]
			var legacy := Round.new(spec)
			spec.worldDetail = 0
			spec.aiDetail = 0
			var zero := Round.new(spec)
			assert(Save._key(legacy,false)==Save._key(zero,false))
			for level in [1,2,3]:
				spec.worldDetail = level
				spec.aiDetail = level if kind in ["race","duel","expedition"] else 0
				var game := Round.new(spec)
				assert(game.world_tier() == level and game.target == legacy.target)
				assert(not spec.design.has("worldDetail") and not spec.design.has("aiDetail"))
				assert(Save._key(game,false)!=Save._key(legacy,false))
				if dimension == "3d" and kind in ["race","duel","expedition","city","workshop"]:
					_resume(spec,game)
				var outcome := Tester.new().play(spec)
				if outcome.won:
					wins += 1
				else:
					print("UNSOLVED ",kind," ",dimension," ",level," ",outcome)
	assert(wins == 84)
	print("PRODUCTION_WORLD_PASS ",wins," playable layouts · 15 checkpoints · rival tactics")
	quit()

func _resume(spec: Dictionary, game: Round) -> void:
	game.slot = "production-world/main"
	var timeline := Timeline.new()
	timeline.setup(game)
	assert(not timeline.has_save())
	game.begin()
	game.step(Round.STEP,Vector2.ZERO)
	assert(timeline.checkpoint(game,true))
	var copy := Round.new(spec)
	copy.slot = game.slot
	timeline.setup(copy)
	assert(timeline.resume(copy) and copy.time == game.time)
	assert(copy.rules == game.rules and timeline.discard_save())

func _ai() -> void:
	var spec := SPEC.duplicate(true)
	spec.aiDetail = 3
	var game := Round.new(spec)
	var race := game.race
	var car := race.rivals[0]
	car.distance = 100
	car.lane = 0
	race.offset = 0
	race.lateral = 67
	var basic := race._overtake(car,0,80,1)
	var evasive := race._overtake(car,0,80,2)
	race.rivals[1].lane = evasive
	race.rivals[1].distance = 140
	assert(absf(basic-evasive)>20 and absf(race._overtake(car,0,80,3)-evasive)>50)
	spec.design.mechanic = "duel"
	game = Round.new(spec)
	var arena := game.duel
	var front := arena.foes[0]
	front.at.x = game.avatar.x+60
	front.wait = 0
	arena.foes[1].windup = 0.4
	arena._enemy(game,front,0.01,0.01,640)
	assert(front.windup == 0)
	arena.foes[1].windup = 0
	arena._enemy(game,front,0.01,0.01,640)
	assert(front.windup > 0)
	spec.design.mechanic = "expedition"
	spec.design.activities = ["run","swim","sail"]
	var routes: Array[Vector2] = []
	for tier in [0,1,2,3]:
		spec.aiDetail = tier
		game = Round.new(spec)
		var crew := game.encounters
		assert(crew.rival == (tier>0))
		if not tier:
			continue
		crew.raid = crew.Raid.ESCAPE
		crew._crew = Vector2(452,320)
		crew._escape = Vector2(730,320)
		game.avatar = Vector2(530,385)
		game.velocity = Vector2(-85,-90)
		game.guarded = true
		crew._contest(game,0.1,false)
		assert(crew._crew not in routes)
		routes.append(crew._crew)
