"""Tests of deploy/compose/set-turn-scope.sh without Docker (ci/turn-check.sh generator).

The peer lists must deny exactly every IPv4 address except the media address (and all of IPv6);
.env changes must be atomic, keep permissions and touch nothing else; discovery must never write a
missing, ambiguous or non-public address. Fake STUN servers on loopback stand in for real ones.
"""
import ipaddress
import json
import os
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import threading

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SCRIPT = os.path.join(ROOT, "deploy", "compose", "set-turn-scope.sh")
RESTRICTED = [ipaddress.ip_network(n) for n in ("0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8",
              "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/4", "240.0.0.0/4")]
failed = False


def check(description, condition, detail=""):
    global failed
    print(("ok    " if condition else "FAIL  ") + description + ("" if condition or not detail else f": {detail}"))
    failed |= not condition


def workdir(env_text):
    directory = tempfile.mkdtemp()
    shutil.copy(SCRIPT, directory)
    with open(os.path.join(directory, ".env"), "w") as f:
        f.write(env_text)
    os.chmod(os.path.join(directory, ".env"), 0o600)
    return directory


def run(directory, *args, stun=None):
    env = {k: v for k, v in os.environ.items() if k != "MEETY_TURN_STUN_SERVERS"}
    if stun is not None:
        env["MEETY_TURN_STUN_SERVERS"] = stun
    result = subprocess.run(["bash", os.path.join(directory, "set-turn-scope.sh"), *args],
                            capture_output=True, text=True, env=env, timeout=60)
    return result.returncode, result.stdout + result.stderr


def read_env(directory):
    values = {}
    for line in open(os.path.join(directory, ".env")).read().splitlines():
        if "=" in line and not line.startswith("#"):
            name, value = line.split("=", 1)
            values.setdefault(name, []).append(value)
    return values


def fake_stun(address):
    """A loopback STUN server answering every Binding request with `address` (XOR-MAPPED-ADDRESS)."""
    udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    udp.bind(("127.0.0.1", 0))

    def serve():
        while True:
            try:
                data, peer = udp.recvfrom(2048)
            except OSError:
                return
            value = struct.pack("!BBHI", 0, 1, 3478 ^ 0x2112, int(ipaddress.IPv4Address(address)) ^ 0x2112A442)
            attribute = struct.pack("!HH", 0x0020, len(value)) + value
            udp.sendto(struct.pack("!HHI", 0x0101, len(attribute), 0x2112A442) + data[8:20] + attribute, peer)

    threading.Thread(target=serve, daemon=True).start()
    return f"127.0.0.1:{udp.getsockname()[1]}"


# Peer lists for representative media addresses: public, private, CGNAT, benchmark, edges.
for address in ["203.0.113.10", "81.2.3.4", "1.0.0.1", "223.255.255.254", "10.1.2.3", "172.31.0.9",
                "192.168.1.20", "100.70.1.1", "198.18.0.5"]:
    directory = workdir("MEETY_RTC_USE_EXTERNAL_IP=true\n")
    code, output = run(directory, "--print", address)
    lines = dict(l.strip().split(": ", 1) for l in output.splitlines() if l.startswith("  "))
    deny = [ipaddress.ip_network(n) for n in json.loads(lines["deny_peer_cidrs"])]
    allow = json.loads(lines["allow_restricted_peer_cidrs"])
    node = ipaddress.IPv4Address(address)
    v4 = sorted((n for n in deny if n.version == 4), key=lambda n: int(n.network_address))
    covered = sum(n.num_addresses for n in v4)
    disjoint = all(int(a.broadcast_address) < int(b.network_address) for a, b in zip(v4, v4[1:]))
    restricted = any(node in r for r in RESTRICTED)
    check(f"{address}: deny is every IPv4 address but {address}, plus all IPv6",
          code == 0 and covered == 2**32 - 1 and disjoint and not any(node in n for n in v4)
          and ipaddress.ip_network("::/0") in deny and lines["node_ip"] == address
          and lines["use_external_ip"] == "false", output)
    check(f"{address}: allowance {'only this address' if restricted else 'empty'}",
          allow == ([f"{address}/32"] if restricted else []), str(allow))
    shutil.rmtree(directory)

# Unusable addresses are refused and .env stays as it was.
for address in ["127.0.0.1", "0.0.0.0", "0.1.2.3", "169.254.1.1", "224.0.0.1", "255.255.255.255", "::1", "nope"]:
    directory = workdir("A=1\n")
    code, _ = run(directory, address)
    check(f"refused: {address}", code == 1 and read_env(directory) == {"A": ["1"]})
    shutil.rmtree(directory)

# --print with --apply is refused: printing never writes, so --apply would silently do nothing.
directory = workdir("A=1\n")
code, output = run(directory, "--print", "--apply", "203.0.113.10")
check("refused: --print together with --apply", code == 1 and read_env(directory) == {"A": ["1"]}, output)
shutil.rmtree(directory)

# .env: one coherent change, permissions kept, other lines and comments untouched, idempotent.
original = "# comment\nMEETY_RTC_USE_EXTERNAL_IP=true\nMEETY_RTC_NODE_IP=\nOTHER=x\nMEETY_TURN_DENY_PEER_CIDRS='[]'\nMEETY_TURN_DENY_PEER_CIDRS='[]'\n"
directory = workdir(original)
code, output = run(directory, "203.0.113.10")
values = read_env(directory)
print_code, printed = run(directory, "--print", "203.0.113.10")
printed_lines = dict(l.strip().split(": ", 1) for l in printed.splitlines() if l.startswith("  "))
check("written: node address, no own discovery, peer lists", code == 0
      and values["MEETY_RTC_NODE_IP"] == ["203.0.113.10"] and values["MEETY_RTC_USE_EXTERNAL_IP"] == ["false"]
      and values["MEETY_TURN_DENY_PEER_CIDRS"] == [f"'{printed_lines['deny_peer_cidrs']}'"]
      and values["MEETY_TURN_ALLOW_PEER_CIDRS"] == ["'[]'"], output)
check("other lines and comments kept, duplicates collapsed", values["OTHER"] == ["x"]
      and open(os.path.join(directory, ".env")).read().startswith("# comment\n"))
check("permissions kept (600), no temporary file left",
      oct(os.stat(os.path.join(directory, ".env")).st_mode & 0o777) == "0o600"
      and sorted(os.listdir(directory)) == [".env", "set-turn-scope.sh"])
before = open(os.path.join(directory, ".env")).read()
code, output = run(directory, "203.0.113.10", "--apply")
check("same address again: unchanged, nothing applied", code == 0 and "unchanged" in output
      and open(os.path.join(directory, ".env")).read() == before, output)
shutil.rmtree(directory)

# Commented placeholders take the values; a set name wins over its placeholder.
directory = workdir("# TURN\n# MEETY_TURN_DENY_PEER_CIDRS=\n# MEETY_TURN_ALLOW_PEER_CIDRS=\n#MEETY_RTC_NODE_IP=\nMEETY_RTC_NODE_IP=\nEND=1\n")
code, output = run(directory, "203.0.113.10")
text = open(os.path.join(directory, ".env")).read().splitlines()
check("placeholders filled in place, set names replaced, nothing appended", code == 0
      and text[1].startswith("MEETY_TURN_DENY_PEER_CIDRS='[") and text[2] == "MEETY_TURN_ALLOW_PEER_CIDRS='[]'"
      and text[3] == "#MEETY_RTC_NODE_IP=" and text[4] == "MEETY_RTC_NODE_IP=203.0.113.10"
      and text[5] == "END=1" and text[6:] == ["MEETY_RTC_USE_EXTERNAL_IP=false"], "\n".join(text))
shutil.rmtree(directory)

# Discovery: a public answer is written; failures, disagreement and non-public answers change nothing.
directory = workdir("MEETY_RTC_USE_EXTERNAL_IP=true\nMEETY_RTC_NODE_IP=\n")
code, output = run(directory, "--discover", stun=fake_stun("198.51.100.7"))
check("discovery: public address written", code == 0 and read_env(directory)["MEETY_RTC_NODE_IP"] == ["198.51.100.7"], output)
code, output = run(directory, "--discover", stun=fake_stun("198.51.100.7"))
check("discovery: same address again is unchanged", code == 0 and "unchanged" in output, output)
before = open(os.path.join(directory, ".env")).read()
for description, stun in [("no STUN answer", "127.0.0.1:9"),
                          ("STUN servers disagree", fake_stun("198.51.100.7") + "," + fake_stun("198.51.100.8")),
                          ("private answer (carrier-grade NAT)", fake_stun("100.64.0.9"))]:
    code, output = run(directory, "--discover", "--apply", stun=stun)
    check(f"discovery: {description}: exit 3, nothing changed",
          code == 3 and open(os.path.join(directory, ".env")).read() == before, output)
code, output = run(directory, "--discover", stun=fake_stun("198.51.100.9"))
check("discovery: a changed address replaces the old one", code == 0 and "before: 198.51.100.7" in output
      and read_env(directory)["MEETY_RTC_NODE_IP"] == ["198.51.100.9"], output)
shutil.rmtree(directory)

sys.exit(1 if failed else 0)
