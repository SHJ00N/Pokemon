# 2:2 AI 방 로비 테스트. 사용: python -I double_lobby_test.py <Server.exe> <Pokemon.db> <결과 파일> <서버 코드 폴더>
# 로비 명령 2로 2:2 AI 방을 만들고, 방 목록의 대전 종류(Mode)와 입장·준비 흐름을 확인한다.
import io, json, socket, subprocess, sys, time

exe, db, out_path = sys.argv[1:4]
out = io.open(out_path, "w", encoding="utf-8")
port = 5096
failures = []
p = lambda *a: print(*a, file=out, flush=True)

def check(cond, msg):
    p(("PASS " if cond else "FAIL ") + msg)
    if not cond:
        failures.append(msg)

server = subprocess.Popen([exe, str(port)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
import atexit; atexit.register(server.kill)
for _ in range(75):  # 서버가 포트를 열 때까지 0.2초마다 확인(최대 15초)
    if server.poll() is not None:
        raise SystemExit(f"서버가 바로 종료됨 (종료 코드 {server.returncode})")
    try:
        socket.create_connection(("127.0.0.1", port), timeout=1).close()
        break
    except OSError:
        time.sleep(0.2)
else:
    raise SystemExit(f"서버가 15초 안에 포트 {port}를 열지 않았다")

class Player:
    def __init__(self, name):
        self.sock = socket.create_connection(("127.0.0.1", port))
        self.sock.settimeout(8.0)
        self.buf = b""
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
                if line.startswith(prefixes):
                    return lines
            self.buf += self.sock.recv(65536)

def room_list(player):
    player.send("ROOM_LIST")
    line = player.read_until("ROOM_LIST ")[-1]
    return {room["RoomId"]: room for room in json.loads(line[len("ROOM_LIST "):])}

single, host, guest = Player("s1"), Player("d1"), Player("d2")
single.send("1")
single_room = int(single.read_until("CREATED")[-1].split()[1])
host.send("2")
lines = host.read_until(("CREATED", "ERROR"))
check(lines[-1].startswith("CREATED"), f"로비 명령 2로 방을 만든다 ({lines[-1]})")
double_room = int(lines[-1].split()[1]) if lines[-1].startswith("CREATED") else -1

rooms = room_list(guest)
check(rooms.get(single_room, {}).get("Mode") == "1v1", f"1:1 방의 Mode는 1v1 ({rooms.get(single_room)})")
check(rooms.get(double_room, {}).get("Mode") == "2v2ai", f"2:2 방의 Mode는 2v2ai ({rooms.get(double_room)})")

guest.send(str(double_room))
check(guest.read_until(("JOINED", "ERROR"))[-1].startswith("JOINED"), "2:2 방에 입장")
host.send("1"); host.read_until("READY"); guest.read_until("PLAYER_READY")
guest.send("1")
check(any(l == "GAME_STARTED" for l in host.read_until("POKEMON_CATALOG")), "둘 다 준비하면 방장에게 GAME_STARTED")
check(any(l == "GAME_STARTED" for l in guest.read_until("POKEMON_CATALOG")), "둘 다 준비하면 참가자에게 GAME_STARTED")

p(f"결과: {'모두 통과' if not failures else str(len(failures)) + '개 실패'}")
sys.exit(1 if failures else 0)
