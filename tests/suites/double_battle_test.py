# 2:2 AI 대전 테스트. 사용: python -I double_battle_test.py <Server.exe> <Pokemon.db> <결과 파일> <서버 코드 폴더>
# 장면마다 서버를 --seed 11 --ai-team <파일>로 새로 띄운다. AI 팀을 고정하므로 AI 규칙(2단계)이 바뀌어도 결과가 같다.
# 마지막 장면만 --ai-team 없이 띄워 AI 팀 규칙(최종 진화체·메가 폼)을 확인한다.
import io, json, os, re, socket, sqlite3, subprocess, sys, time

exe, db, out_path = sys.argv[1:4]
out = io.open(out_path, "w", encoding="utf-8")
port = 5097
con = sqlite3.connect(f"file:{db}?mode=ro", uri=True)
failures = []
PROMPTS = ("CHOOSE_ACTION", "CHOOSE_SWITCH", "CHOOSE_SWITCH_MIDTURN", "WAIT_SWITCH", "LOCKED", "OUT", "BATTLE_END")
p = lambda *a: print(*a, file=out, flush=True)

def check(cond, msg):
    p(("PASS " if cond else "FAIL ") + msg)
    if not cond:
        failures.append(msg)

def mon(pid, *moves):
    """플레이어 포켓몬: 준 기술을 앞에 두고, 배우는 기술을 번호 순으로 채워 최대 4개."""
    learnset = [m for (m,) in con.execute("SELECT move_id FROM PokemonLearnset WHERE pokemon_id=? ORDER BY move_id", (pid,))]
    for move in moves:
        if move not in learnset:
            raise SystemExit(f"{pid}번은 기술 {move}를 배우지 않는다")
    chosen = list(moves) + [m for m in learnset if m not in moves]
    return {"PokemonId": pid, "MoveIds": chosen[:min(4, len(learnset))]}

SPLASH, PSYCHIC, EARTHQUAKE, EXPLOSION, SELF_DESTRUCT, CALM_MIND = 150, 94, 89, 153, 120, 347
# AI 팀 (튀어오르기만 쓴다 → AI가 우리를 공격하지 않는다)
BULKY_AI = [{"PokemonId": pid, "MoveIds": [SPLASH]} for pid in (202, 321, 320, 184, 36, 350)]   # 마자용·고래왕 등
WEAK_AI = [{"PokemonId": pid, "MoveIds": [SPLASH]} for pid in (129, 349, 283, 265, 10, 13)]     # 잉어킹·빈티나 등

servers = []   # 장면이 예외로 끝나도 서버가 남지 않게 모두 기억해 두고 끝낸다

def stop_servers():
    while servers:
        server = servers.pop()
        server.kill(); server.wait()

import atexit; atexit.register(stop_servers)

out_dir = os.path.dirname(os.path.abspath(out_path))
server_log = os.path.join(out_dir, "double_server_log.txt")   # 서버 콘솔 출력 (AI 팀 확인용)
# 랭킹은 서버 실행 폴더의 ranking.json에 쌓인다. 테스트마다 빈 랭킹에서 시작한다.
ranking_path = os.path.join(os.path.dirname(os.path.abspath(exe)), "ranking.json")
if os.path.exists(ranking_path):
    os.remove(ranking_path)

def start_server(ai_team, seed=11):
    """ai_team이 None이면 AI 팀을 규칙대로 무작위로 만든다."""
    stop_servers()   # 같은 포트를 쓰므로 앞 장면의 서버를 먼저 끝낸다
    args = [exe, str(port), "--seed", str(seed)]
    if ai_team is not None:
        team_path = os.path.join(out_dir, "double_ai_team.json")
        with open(team_path, "w", encoding="utf-8") as f:
            json.dump(ai_team, f)
        args += ["--ai-team", team_path]
    log = open(server_log, "w", encoding="utf-8")
    server = subprocess.Popen(args, stdout=log, stderr=subprocess.STDOUT)
    log.close()
    servers.append(server)
    for _ in range(75):
        if server.poll() is not None:
            raise SystemExit(f"서버가 바로 종료됨 (종료 코드 {server.returncode})")
        try:
            socket.create_connection(("127.0.0.1", port), timeout=1).close()
            return server
        except OSError:
            time.sleep(0.2)
    server.kill()
    raise SystemExit("서버가 15초 안에 포트를 열지 않았다")

class Player:
    def __init__(self, name):
        self.sock = socket.create_connection(("127.0.0.1", port))
        self.sock.settimeout(10.0)
        self.buf = b""
        self.state = None
        self.logs = []
        self.battle_packets = []
        self.send(f"NAME {name}")
        self.read_until("NAME_ACCEPTED")

    def send(self, text): self.sock.sendall((text + "\n").encode())

    def read_until(self, prefixes):
        lines = []
        while True:
            while b"\n" in self.buf:
                line, self.buf = self.buf.split(b"\n", 1)
                line = line.decode("utf-8")
                lines.append(line)
                if line.startswith("DOUBLE_"):
                    self.battle_packets.append(line)
                if line.startswith("DOUBLE_STATE "):
                    self.state = json.loads(line[len("DOUBLE_STATE "):])
                if line.startswith("BATTLE_LOG "):
                    self.logs.append(line[len("BATTLE_LOG "):])
                if line.startswith(prefixes):
                    return lines
            data = self.sock.recv(65536)
            if not data:
                raise ConnectionError("서버가 접속을 끊었다")
            self.buf += data

    def prompt(self):
        return self.read_until(PROMPTS)[-1]

    def error_of(self, command):
        self.send(command)
        return self.read_until(("ERROR",))[-1]

def setup(ai_team, host_team, guest_team, seed=11, names=("h", "g")):
    server = start_server(ai_team, seed)
    host, guest = Player(names[0]), Player(names[1])
    host.send("2")
    room = host.read_until("CREATED")[-1].split()[1]
    guest.send(room); guest.read_until("JOINED")
    host.send("1"); host.read_until("READY"); guest.read_until("PLAYER_READY")
    guest.send("1")
    host.read_until("POKEMON_CATALOG"); guest.read_until("POKEMON_CATALOG")
    host.send("SELECT_TEAM " + json.dumps(host_team, separators=(",", ":"))); host.read_until("SELECTION_ACCEPTED")
    guest.send("SELECT_TEAM " + json.dumps(guest_team, separators=(",", ":")))
    return server, host, guest, host.prompt(), guest.prompt()

def scene(name, run):
    p(f"\n[{name}]")
    try:
        run()
    except Exception as error:   # 장면 하나가 멈춰도 다음 장면은 계속한다
        check(False, f"{name}: 예외 {type(error).__name__}: {error}")
    finally:
        stop_servers()

def name_of(view):
    return view["Pokemon"]["Name"]

MEWTWO, ALAKAZAM, GARCHOMP, DUSKNOIR, GOLEM, ELECTRODE, WEEZING, SNORLAX = 150, 65, 445, 477, 76, 101, 110, 143

def test_start():
    server, host, guest, hp, gp = setup(BULKY_AI, [mon(MEWTWO, PSYCHIC), mon(SNORLAX), mon(GOLEM)],
                                        [mon(ALAKAZAM, PSYCHIC), mon(DUSKNOIR), mon(ELECTRODE)])
    check(hp == "CHOOSE_ACTION" and gp == "CHOOSE_ACTION", f"양쪽 첫 안내가 CHOOSE_ACTION ({hp}, {gp})")
    hs, gs = host.state, guest.state
    check(hs is not None and gs is not None, "양쪽이 DOUBLE_STATE를 받음")
    check(hs["MySlot"] == 0 and gs["MySlot"] == 1, f"내 자리: 방장 0, 참가자 1 ({hs['MySlot']}, {gs['MySlot']})")
    check(len(hs["Allies"]) == 2 and len(hs["Opponents"]) == 2, "우리 편 2자리, 상대 2자리")
    check(all(slot["Pokemon"] for slot in hs["Allies"] + hs["Opponents"]), "네 자리 모두 포켓몬이 나와 있음")
    check([slot["Owner"] for slot in hs["Allies"]] == ["h", "g"] and hs["Opponents"][0]["Owner"] == "AI", "자리 주인 표시")
    check(len(hs["Team"]) == 3 and hs["MyActive"] == 0, f"내 팀 3마리, 첫 포켓몬 출전 ({len(hs['Team'])}, {hs['MyActive']})")
    check(len(hs["MoveTargets"]) == len(hs["Team"][0]["Moves"]) and hs["MoveTargets"][0] == "selected-pokemon",
          f"기술 대상 종류 ({hs['MoveTargets']})")
    return server

def test_target():
    server, host, guest, _, _ = setup(BULKY_AI, [mon(MEWTWO, PSYCHIC), mon(SNORLAX), mon(GOLEM)],
                                      [mon(DUSKNOIR), mon(ALAKAZAM), mon(ELECTRODE)])
    right = name_of(host.state["Opponents"][1])
    host.send("USE_MOVE 1 TARGET 2"); guest.send("USE_MOVE 1")
    host.prompt(); guest.prompt()
    check(any(l.startswith("뮤츠의 사이코키네시스! [상대 " + right + "]") for l in host.logs),
          f"TARGET 2가 상대 오른쪽({right})을 맞힘: {[l for l in host.logs if '사이코' in l]}")
    check(any(line.startswith("DOUBLE_EFFECT 14 Player OpponentRight ") for line in host.battle_packets)
          and any(line.startswith("DOUBLE_EFFECT 14 Ally OpponentRight ") for line in guest.battle_packets),
          "상대 오른쪽을 때리는 공격을 두 플레이어의 시점에 맞춰 전송")
    return server

def test_spread():
    server, host, guest, _, _ = setup(BULKY_AI, [mon(GARCHOMP, EARTHQUAKE), mon(SNORLAX), mon(GOLEM)],
                                      [mon(DUSKNOIR, CALM_MIND), mon(ALAKAZAM), mon(ELECTRODE)])
    partner = name_of(host.state["Allies"][1])
    host.send("USE_MOVE 1"); guest.send("USE_MOVE 1")
    host.prompt(); guest.prompt()
    lines = [l for l in host.logs if l.startswith("한카리아스의 지진! [")]
    check(len(lines) == 3, f"지진이 상대 둘과 아군을 맞힘 (3줄): {lines}")
    check(any(l.startswith(f"한카리아스의 지진! [{partner}]") for l in lines), f"아군({partner})도 맞음")
    for player, expected_source, targets in [(host, "Player", {"Ally", "OpponentLeft", "OpponentRight"}),
                                              (guest, "Ally", {"Player", "OpponentLeft", "OpponentRight"})]:
        attacks = [(index, line.split()[3]) for index, line in enumerate(player.battle_packets)
                   if line.startswith(f"DOUBLE_EFFECT 5 {expected_source} ")]
        check({target for _, target in attacks} == targets, f"{expected_source}의 범위 연출 대상 3자리")
        boundaries = [index for index, _ in attacks] + [len(player.battle_packets)]
        check(len(attacks) == 3 and all(any(line.startswith("DOUBLE_STATE ") for line in player.battle_packets[start + 1:end])
                                        for start, end in zip(boundaries, boundaries[1:])),
              f"{expected_source}의 각 타격 결과를 다음 피격 연출 전에 전송")
    return server

def test_retarget():
    server, host, guest, _, _ = setup(WEAK_AI, [mon(MEWTWO, PSYCHIC), mon(SNORLAX), mon(GOLEM)],
                                      [mon(ALAKAZAM, PSYCHIC), mon(DUSKNOIR), mon(ELECTRODE)])
    left, right = name_of(host.state["Opponents"][0]), name_of(host.state["Opponents"][1])
    host.send("USE_MOVE 1 TARGET 1"); guest.send("USE_MOVE 1 TARGET 1")
    host.prompt(); guest.prompt()
    check(any(f"상대 {left}" in l and "쓰러졌다" in l for l in host.logs), f"빠른 뮤츠가 상대 왼쪽({left})을 쓰러뜨림")
    check(any(l.startswith(f"후딘의 사이코키네시스! [상대 {right}]") for l in host.logs),
          f"쓰러진 대상을 노린 후딘의 공격은 상대 오른쪽({right})으로 감: {[l for l in host.logs if '후딘' in l]}")
    return server

def test_simultaneous_faint():
    server, host, guest, _, _ = setup(WEAK_AI, [mon(GOLEM, EXPLOSION), mon(SNORLAX), mon(MEWTWO)],
                                      [mon(DUSKNOIR, CALM_MIND), mon(ALAKAZAM), mon(ELECTRODE)])
    host.send("USE_MOVE 1"); guest.send("USE_MOVE 1")
    hp, gp = host.prompt(), guest.prompt()
    check(hp == "CHOOSE_SWITCH" and gp == "WAIT_SWITCH", f"대폭발 뒤 방장만 교체를 고름 ({hp}, {gp})")
    check(all(slot["Pokemon"] and slot["Pokemon"]["CurrentHp"] > 0 for slot in host.state["Opponents"]),
          "AI는 쓰러진 두 자리를 바로 다시 채움")
    host.send("SWITCH 2")
    hp, gp = host.prompt(), guest.prompt()
    check(hp == "CHOOSE_ACTION" and gp == "CHOOSE_ACTION", f"교체 뒤 다음 턴 ({hp}, {gp})")
    return server

def test_partner_out():
    server, host, guest, _, _ = setup(BULKY_AI,
                                      [mon(GOLEM, SELF_DESTRUCT), mon(ELECTRODE, SELF_DESTRUCT), mon(WEEZING, SELF_DESTRUCT)],
                                      [mon(DUSKNOIR, CALM_MIND), mon(ALAKAZAM), mon(SNORLAX)])
    for replacement in ("SWITCH 2", "SWITCH 3", None):
        host.send("USE_MOVE 1"); guest.send("USE_MOVE 1")
        hp, gp = host.prompt(), guest.prompt()
        if replacement:
            host.send(replacement)
            host.prompt(); guest.prompt()
    check(hp == "OUT", f"방장 포켓몬이 모두 쓰러지면 OUT ({hp})")
    check(gp == "CHOOSE_ACTION", f"참가자는 계속 CHOOSE_ACTION ({gp})")
    check(guest.state["Allies"][0]["Pokemon"] is None, "방장 자리가 빈 자리로 보임")
    e = guest.error_of("USE_MOVE 1 TARGET 3")
    check("대상" in e, f"빈 아군 자리를 대상으로 고르면 거절: {e}")
    e = guest.error_of("USE_MOVE 1 TARGET 4")
    check("1~3" in e, f"범위 밖 대상 번호는 거절: {e}")
    guest.send("USE_MOVE 1")
    check(guest.prompt() == "CHOOSE_ACTION", "방장이 빠져도 참가자와 AI만으로 턴이 진행됨")
    return server

def test_partner_leaves():
    server, host, guest, _, _ = setup(BULKY_AI, [mon(MEWTWO), mon(SNORLAX), mon(GOLEM)],
                                      [mon(ALAKAZAM), mon(DUSKNOIR), mon(ELECTRODE)])
    guest.sock.close()
    check(host.prompt() == "BATTLE_END LOSE LEFT", "팀원이 나가면 남은 사람은 BATTLE_END LOSE LEFT")
    return server

def play_to_end(host, guest, hp, gp):
    prompts = {host: hp, guest: gp}
    for _ in range(60):
        if all(prompt.startswith("BATTLE_END") for prompt in prompts.values()):
            break
        for player, prompt in prompts.items():
            if prompt == "CHOOSE_ACTION":
                player.send("USE_MOVE 1")
        prompts = {player: player.prompt() for player in prompts}
    return prompts[host], prompts[guest]

def test_full_battle():
    server, host, guest, hp, gp = setup(WEAK_AI, [mon(MEWTWO, PSYCHIC), mon(SNORLAX), mon(GOLEM)],
                                        [mon(ALAKAZAM, PSYCHIC), mon(DUSKNOIR), mon(ELECTRODE)])
    hp, gp = play_to_end(host, guest, hp, gp)
    check(hp == "BATTLE_END WIN" and gp == "BATTLE_END WIN",
          f"AI 6마리를 모두 쓰러뜨리면 둘 다 BATTLE_END WIN ({hp}, {gp})")
    return server

def last_streak(player):
    return [line for line in player.read_until("STREAK") if line.startswith("STREAK")][-1]

def test_continue():
    """이기면 1점(연승), 둘 다 CONTINUE → 같은 팀·HP·PP 회복으로 다음 전투. 랭킹에 최고 연승이 남는다."""
    server, host, guest, hp, gp = setup(WEAK_AI, [mon(MEWTWO, PSYCHIC), mon(SNORLAX), mon(GOLEM)],
                                        [mon(ALAKAZAM, PSYCHIC), mon(DUSKNOIR), mon(ELECTRODE)], names=("연승h", "연승g"))
    first_team = [member["Pokemon"]["PokemonId"] for member in host.state["Team"]]
    hp, gp = play_to_end(host, guest, hp, gp)
    check(hp == gp == "BATTLE_END WIN", f"첫 전투 승리 ({hp}, {gp})")
    host_streak, guest_streak = last_streak(host), last_streak(guest)
    check(host_streak == guest_streak == "STREAK 1", f"이기면 둘 다 연승 1 ({host_streak}, {guest_streak})")
    host.send("CONTINUE")
    check(host.read_until(("CONTINUE_REQUESTED",))[-1] == "CONTINUE_REQUESTED", "먼저 고른 사람은 CONTINUE_REQUESTED")
    check(guest.read_until(("PLAYER_CONTINUE",))[-1] == "PLAYER_CONTINUE", "팀원에게 PLAYER_CONTINUE")
    e = host.error_of("CONTINUE")
    check("이미" in e, f"두 번 고르면 거절: {e}")
    guest.send("CONTINUE")
    nb = host.read_until(("NEXT_BATTLE",))[-1]
    guest.read_until(("NEXT_BATTLE",))
    check(nb == "NEXT_BATTLE 2", f"둘 다 고르면 NEXT_BATTLE 2 ({nb})")
    hp, gp = host.prompt(), guest.prompt()
    check(hp == gp == "CHOOSE_ACTION", f"포켓몬을 다시 고르지 않고 바로 다음 전투 ({hp}, {gp})")
    team = host.state["Team"]
    check([member["Pokemon"]["PokemonId"] for member in team] == first_team, "처음에 고른 팀 그대로")
    check(all(member["Pokemon"]["CurrentHp"] == member["Pokemon"]["MaxHp"] for member in team), "HP 모두 회복")
    check(all(move["Pp"] == move["MaxPp"] for member in team for move in member["Moves"]), "PP 모두 회복")
    hp, gp = play_to_end(host, guest, hp, gp)
    streak = last_streak(host)
    check(hp == "BATTLE_END WIN" and streak == "STREAK 2", f"두 번째도 이기면 연승 2 ({hp}, {streak})")
    host.send("LEAVE")
    host.read_until(("LEFT",))
    host.send("RANKING")
    ranking = json.loads(host.read_until(("RANKING ",))[-1][len("RANKING "):])
    check({"Nickname": "연승h", "BestStreak": 2} in ranking and {"Nickname": "연승g", "BestStreak": 2} in ranking,
          f"랭킹에 두 사람 모두 최고 연승 2: {ranking}")
    return server

def test_ai_final_evolutions():
    """AI는 최종 진화체만 쓴다 (고를 수 있는 폼으로 더 진화하지 않음). 메가진화할 수 있으면 메가 폼으로 나온다."""
    selectable = {pid for (pid,) in con.execute(
        "SELECT pokemon_id FROM Pokemon WHERE is_selectable = 1 AND species_id <= 905 AND species_id NOT IN (201, 235)")}
    evolves = {}
    for src, dst in con.execute("SELECT from_pokemon_id, to_pokemon_id FROM PokemonEvolution"):
        evolves.setdefault(src, set()).add(dst)
    mega_base = dict(con.execute(
        "SELECT pokemon_id, base_pokemon_id FROM PokemonFormChange WHERE method = 'mega' AND pokemon_id <= 10090"))
    has_mega = set(mega_base.values())
    seen = []
    for seed in (1, 2, 3, 4, 5):
        setup(None, [mon(MEWTWO), mon(SNORLAX), mon(GOLEM)], [mon(ALAKAZAM), mon(DUSKNOIR), mon(ELECTRODE)], seed=seed)
        stop_servers()
        with open(server_log, encoding="utf-8") as f:
            line = next(l for l in f if "AI 팀:" in l)
        for entry in line.split("AI 팀:")[1].strip().split(", "):   # 이름#번호(기술#번호/...)
            match = re.fullmatch(r"(.+)#(\d+)\((.*)\)", entry)
            moves = [int(move.rsplit("#", 1)[1]) for move in match.group(3).split("/")]
            seen.append((match.group(1), int(match.group(2)), moves))
    check(len(seen) == 30, f"AI 팀 5개 x 6마리 ({len(seen)})")
    not_final = [(name, pid) for name, pid, _ in seen if evolves.get(mega_base.get(pid, pid), set()) & selectable]
    check(not not_final, f"모두 최종 진화체: 아닌 것 {not_final}")
    not_mega = [(name, pid) for name, pid, _ in seen if pid in has_mega]
    check(not not_mega, f"메가진화할 수 있는 포켓몬은 메가 폼으로 나옴: 아닌 것 {not_mega}")
    not_selectable = [(name, pid) for name, pid, _ in seen if mega_base.get(pid, pid) not in selectable]
    check(not not_selectable, f"플레이어가 고를 수 있는 포켓몬만 나옴: 아닌 것 {not_selectable}")
    info = {mid: (category, power) for mid, category, power in con.execute("SELECT move_id, category, power FROM PokemonMove")}
    OHKO = {12, 32, 90, 329}   # 가위자르기·뿔드릴·땅가르기·절대영도
    weak = [(name, mid, info[mid][1]) for name, _, moves in seen for mid in moves
            if info[mid][0] != "변화" and not ((info[mid][1] or 0) >= 70 or mid in OHKO)]
    check(not weak, f"공격 기술은 위력 70 이상(일격필살기 제외): 아닌 것 {weak}")
    bad_count = [(name, moves) for name, _, moves in seen
                 if len(moves) != 4 or sum(info[mid][0] == "변화" for mid in moves) > 1]
    check(not bad_count, f"기술 4개, 변화기는 1개까지: 아닌 것 {bad_count}")
    p("  AI 포켓몬: " + ", ".join(name for name, _, _ in seen))

for name, run in [("시작 화면", test_start), ("대상 고르기", test_target), ("범위 기술", test_spread),
                  ("쓰러진 대상 다시 고르기", test_retarget), ("동시에 쓰러짐", test_simultaneous_faint),
                  ("한 사람 포켓몬이 모두 쓰러짐", test_partner_out), ("팀원 퇴장", test_partner_leaves),
                  ("끝까지 진행", test_full_battle), ("이긴 뒤 진행하기·연승·랭킹", test_continue),
                  ("AI는 최종 진화체만", test_ai_final_evolutions)]:
    scene(name, run)
p(f"\n결과: {'모두 통과' if not failures else str(len(failures)) + '개 실패'}")
sys.exit(1 if failures else 0)
