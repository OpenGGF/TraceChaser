-- Sonic CD (USA), BizHawk 2.11/GPGX. Read-only, scratch CSV, one stage.
-- RAM labels: src/Level/_Definitions.inc and src/_Include/Main CPU Variables.inc
-- in scddisasm 1ecc5f3af7ccfbe26c6c58c96e6e5bcfdd15d6ff.
local output = assert(os.getenv("OGGF_OUT"), "Set OGGF_OUT through run_bizhawk_lua.sh")
local movie_hash = assert(os.getenv("OGGF_BIZHAWK_MOVIE_SHA256"), "Use run_bizhawk_lua.sh")
assert(movie.isloaded() and movie.length() > 1, "Load a power-on Sonic CD (USA) BK2")
assert(emu.getsystemid() == "GEN" and emu.framecount() == 0, "Use GPGX from power-on")

local function u8(address) return mainmemory.read_u8(address) end
local function u16(address) return mainmemory.read_u16_be(address) end
local player = 0xD000
local function in_stage()
    return u8(0x1957) == 1 and u8(0xF600) < 0x80 and u8(player) == 1
end
local function can_arm()
    return in_stage() and u16(0x1580) == 0 and u16(0x1906) == 0 and u16(player + 0x3E) == 0
end
local function stage()
    return ("%d,%d,%d,%d"):format(u8(0x1506), u8(0x1507) + 1, u8(0x152E) % 128, u8(0x156A))
end

client.invisibleemulation(true)
client.speedmode(400)
-- Native recording discards the detection frame and leaves the final BK2 row unconsumed.
local last = movie.length() - 1
while emu.framecount() < last and not can_arm() do emu.frameadvance() end
assert(emu.framecount() < last, "Stage entry did not arm before movie end")
local armed_stage = stage()
local existing = io.open(output, "r")
if existing then existing:close(); error("Diagnostic output already exists: " .. output) end
local file = assert(io.open(output, "w"))
assert(file:write("scd-stage-diagnostic-v1,", movie_hash, ",", emu.framecount(), ",",
    armed_stage, ",", u16(player + 0x08), ",", u16(player + 0x0C), "\n"))
assert(file:write("completed_frame,camera_x,camera_y,rings,gameplay_frame_counter,vblank_counter,"
    .. "player_x,player_y,player_x_sub,player_y_sub,player_x_speed,player_y_speed,player_g_speed,"
    .. "player_angle,player_routine,player_status_byte,player_animation_id,player_mapping_frame,lagged,lagcount\n"))

while emu.framecount() < last do
    emu.frameadvance()
    if not in_stage() then break end
    assert(file:write(table.concat({
        emu.framecount(), u16(0xF700), u16(0xF704), u16(0x1512), u16(0x1504), u16(0x190C),
        u16(player + 0x08), u16(player + 0x0C), u16(player + 0x0A), u16(player + 0x0E),
        u16(player + 0x10), u16(player + 0x12), u16(player + 0x14),
        u8(player + 0x26), u8(player + 0x24), u8(player + 0x22), u8(player + 0x1C), u8(player + 0x1A),
        emu.islagged() and 1 or 0, emu.lagcount(),
    }, ","), "\n"))
end
assert(file:close())
client.exit()
