"""Connects the app on the emulator to a server and checks when the phone switches its screen off."""
import re, subprocess, sys, time


def adb(*args):
    return subprocess.run(["adb", *args], check=True, capture_output=True).stdout


def shell(*args):
    return adb("shell", *args).decode()


def tap(name):
    for _ in range(10):
        shell("uiautomator", "dump", "/sdcard/ui.xml")
        screen = shell("cat", "/sdcard/ui.xml")
        for node in re.findall(r"<node [^>]*>", screen):
            box = re.search(r'bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"', node)
            if box and re.search(rf'(text|content-desc)="{re.escape(name)}"', node):
                x1, y1, x2, y2 = map(int, box.groups())
                shell("input", "tap", str((x1 + x2) // 2), str((y1 + y2) // 2))
                time.sleep(3)
                return
        time.sleep(2)
    sys.exit(f"No '{name}' on the screen: {re.findall(r'(?:text|content-desc)=\"([^\"]+)', screen)}")


def awake_after(seconds):
    time.sleep(seconds)
    return "mWakefulness=Awake" in shell("dumpsys", "power")


# The text boxes go by their examples. The labels above them do nothing when tapped.
tap("https://server.example.ts.net:8443")
shell("input", "text", "http://127.0.0.1:8080")
tap("ABCD-EFGH")
shell("input", "text", sys.argv[1])
shell("input", "keyevent", "111")
tap("Connect")
tap("Recipes")

shell("svc", "power", "stayon", "false")
shell("settings", "put", "system", "screen_off_timeout", "10000")
tap("Pancakes")
with open("pictures/recipe.png", "wb") as f:
    f.write(adb("exec-out", "screencap", "-p"))
with_recipe = awake_after(25)
tap("Back")
with_list = awake_after(25)
print(f"Screen on after 25 s with a 10 s limit: {with_recipe} on a recipe, {with_list} on the list of recipes")
sys.exit(0 if with_recipe and not with_list else 1)
