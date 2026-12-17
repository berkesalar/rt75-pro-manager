"""RT75 PRO key layout: OpenRGB grid cell -> keyboard colour slot -> position in the preview."""
import json
import pathlib

ROWS, COLS = 6, 16
NUM_LEDS = ROWS * COLS          # what OpenRGB is told; cells without a key are ignored
FRAME_BYTES = 384               # keyboard colour buffer: 128 slots x R,G,B

NAMES = {"[10,1,0,0]": "Fn", "-_": "-", "=+": "=", "Backspace": "Bksp", "LShift": "Shift", "RShift": "Shift",
         "LCtrl": "Ctrl", "RCtrl": "Ctrl", "LWin": "Win", "LAlt": "Alt", "RAlt": "Alt"}
# Drawing only: widths in key units. Keys not listed are 1 unit wide.
WIDTHS = {"Backspace": 2, "Tab": 1.5, "\\": 1.5, "Caps": 1.75, "Enter": 2.25, "LShift": 2.25, "RShift": 1.75,
          "LCtrl": 1.25, "LWin": 1.25, "LAlt": 1.25, "Space": 6.25}
GAPS_BEFORE = {"F1": 0.25, "F5": 0.25, "F9": 0.25}


def load_keys():
    """One dict per key: name, cell (index in OpenRGB's grid), slot, x, y, w."""
    data = json.loads(pathlib.Path(__file__).with_name("rt75-led-map.json").read_text(encoding="utf-8-sig"))
    keys = []
    for row in range(ROWS):
        x = 0.0
        for k in sorted((k for k in data["keys"] if k["gridRow"] == row), key=lambda k: k["gridCol"]):
            w = WIDTHS.get(k["key"], 1)
            x += GAPS_BEFORE.get(k["key"], 0)
            keys.append({"name": NAMES.get(k["key"], k["key"]), "cell": row * COLS + k["gridCol"],
                         "slot": k["slot"], "x": x, "y": row + (0.25 if row else 0), "w": w})
            x += w
    return keys


def to_keyboard_frame(colours, keys):
    """OpenRGB's 96 x RGB grid -> the keyboard's 384-byte slot buffer."""
    out = bytearray(FRAME_BYTES)
    for k in keys:
        out[k["slot"] * 3:k["slot"] * 3 + 3] = colours[k["cell"] * 3:k["cell"] * 3 + 3]
    return bytes(out)
