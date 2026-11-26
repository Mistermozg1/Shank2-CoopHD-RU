-- Shank 2 campaign co-op experiment (coop-anything).
-- Loaded by the engine's gamemode params loader for levels whose paramfile = "coop".
-- `type` picks the C++ game mode. Change it to "survival" / "sandbox" to try the other modes.
Params =
{
	type = "campaign",
	name = "coop",
	maxwave = 0,
	numbombs = 0,
	bombs = {},
	maxdamagemodifier = 1,
	loseeffect = "fadetoblack.peg",
	music = "shank/music/musicMultiplayer",
	ambient = "shank/ambience/warfare",
	shop = {},
	waves = {},
	waveprobs = {},
	specialwaves = {},
	lulls = {},
	lullprobs = {},
	speciallulls = {},
}
