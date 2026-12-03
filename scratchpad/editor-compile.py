"""Whitelist (editor) build check: opens the votv project in an editor this script owns, waits for the compile,
prints compile_status for local.votv and closes the editor again. Usage: python scratchpad/editor-compile.py [out.json]"""
import json, os, subprocess, sys, time

root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
engine = os.environ.get("FACEPUNCH_ENGINE") or "D:/_Games/Steam/steamapps/common/sbox"
cli = subprocess.Popen([engine + "/bin/managed/sbox-cli.exe", "--project", root + "/votv", "--startup-timeout", "400"],
                       stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8", bufsize=1)
next_id = 0

def call(method, params=None, notify=False):
    global next_id
    message = {"jsonrpc": "2.0", "method": method, "params": params or {}}
    if not notify:
        next_id += 1
        message["id"] = next_id
    cli.stdin.write(json.dumps(message) + "\n")
    cli.stdin.flush()
    while not notify:
        line = cli.stdout.readline()
        if not line:
            sys.exit("sbox-cli closed the connection")
        reply = json.loads(line)
        if reply.get("id") == next_id:
            if "error" in reply:
                sys.exit(f"{method}: {reply['error']}")
            return reply["result"]

def tool(name):
    result = call("tools/call", {"name": name, "arguments": {}})
    return result.get("structuredContent") or json.loads(result["content"][0]["text"])

try:
    call("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "editor-compile", "version": "1"}})
    call("notifications/initialized", notify=True)
    deadline = time.time() + 600
    # NeedsBuild stays true until the editor has compiled the current sources.
    while True:
        status = tool("compile_status")
        votv = next((c for c in status["Compilers"] if c["Name"] == "local.votv"), None)
        if votv and not status["IsBuilding"] and not votv["NeedsBuild"] and not votv["IsBuilding"]:
            break
        if time.time() > deadline:
            sys.exit("compile did not finish: " + json.dumps(status)[:2000])
        time.sleep(3)
    if len(sys.argv) > 1:
        json.dump(status, open(sys.argv[1], "w"), indent=2)
    others = {c["Name"]: (c["Errors"], c["Warnings"]) for c in status["Compilers"] if c["Errors"] or c["Warnings"]}
    print(json.dumps({"local.votv": votv, "OtherCompilersWithDiagnostics": others}, indent=2))
    sys.exit(0 if votv["Success"] and not votv["Errors"] and not votv["Warnings"] else 2)
finally:
    cli.stdin.close()  # closes the editor this script opened
    cli.wait(timeout=120)
