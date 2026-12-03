# How to scan

1. At Alpha, power on **Coordinates** and **Download** at the breakers. Aim at **Use coordinates** and press **E**. Press **Esc** to leave the screen.
2. Use **W/A/S/D** to move the selected cursor. Press **1**, **2** or **3** to select radar vertex 1, 2 or 3. **Left Alt** cycles vertex 1 → 2 → 3 → view cursor, and is the only key that selects the view cursor. The log numbers vertices from 0, so key **1** logs `CURSOR MODE: [0]`. You can also select a cursor using the buttons under the screen. Release the keys early to let the cursor drift to a stop.
3. Find a return on the sky map. **Left Shift** runs a quick scan. Direction lines and distance labels show where to look for about three seconds. Quick scan also tries to catch anything already inside the triangle and starts the shared cooldown.
4. Move the three vertices so the return sits inside the triangle's inscribed circle. Keep the sides under 740 sky units. **Ctrl+1 / Ctrl+2 / Ctrl+3** brings that radar vertex to the view cursor and uses half the shared cooldown. The **Bring coordinate** buttons under the screen do the same. With module 31 installed, the circle stays visible. Yellow returns need clockwise vertex order 1 → 2 → 3 on screen and orange returns need counterclockwise order. To reverse the order, swap the positions of two vertices. Module 30 handles the winding check automatically.
5. Let the vertices settle and press **Enter**. The log shows **Area Scan**, **Approximation** and **Analysis**. After a successful ping the dishes start at staggered intervals, turn left or right, pause, tilt, then stop. Wait for the download console to indicate that the signal is ready.
6. At **Download**, use the two filter toggles to sweep frequency and polarity. Hover over a knob and scroll up or down to change the signed sweep speed. Use the coarse knobs to find the signal, then switch to the fine knobs. Cycle **Polarity Direction** through Right, Linear and Left until the polarity match responds. Stop each sweep near its peak and keep both matches as close to 100% as possible.
7. When both the detector and data download reach **100%**, press **Save signal**. Your recording is now in **Playback**. The cap over **Delete signal** protects the discard button.

## Keys

| Key | This port | Original VotV (`list_keybinds`) |
| --- | --- | --- |
| **W/A/S/D** | Move the selected cursor | Same (`coord_up/left/down/right`) |
| **1 / 2 / 3** | Select radar vertex 1 / 2 / 3 | Bring radar 1 / 2 / 3 (`coord_bringTarget_1..3`) |
| **Ctrl+1 / 2 / 3** | Bring radar vertex 1 / 2 / 3 to the view cursor | Unbound |
| **Left Alt** | Cycle vertex 1 → 2 → 3 → view | Same (`coord_switchTarget`) |
| **Left Shift** | Quick scan | Same (`coord_quickScan`) |
| **Enter** | Ping | Same (`coord_ping`) |

The original game has no key that selects one vertex directly. Its 1/2/3 keys bring a vertex to the view cursor. This port gives 1/2/3 to selection, so bringing moved to the same digits with **Ctrl** held.

## What a ping looks like

Outside a ping the triangle is not drawn. You see the three vertex labels, three small arrows around the centre of the screen that point at the vertices with their distances, and the yellow brackets at the centre.

1. **Area Scan:** the three sides grow out of their vertices at the same time.
2. **Approximation:** a thin line grows from each vertex to the centre of the inscribed circle.
3. **Analysis:** a thin white circle grows from that centre until it touches the sides.

The finished figure stays for one second while the result is logged, then disappears. The stages take 6 : 3 : 2 of the ping time.

## Coordinates log errors

| Log | Meaning |
| --- | --- |
| **[1] Satellites are active** | Wait for the dishes to finish and power down. |
| **[2] No signal in the local area** | No return overlaps the incircle. Reposition the triangle. |
| **[3] Invalid object** | The return has no valid object identifier. Try another return. |
| **[4] Triangulation rotation error** | Reverse the triangle's winding and retry. |
| **[5] Signal stronger than the sensor** | The original game's reserved radius-check error. Its normal gather path cannot produce it. |
| **[6] Inner circle too small** | A return overlapped the incircle but failed the catch roll. Centre it more accurately or widen the triangle. |
| **Invalid area or offset radar** | The vertices are still moving, too far apart or form a circle of radius at most 1. |
| **Coordinate radar error / communication error** | A coordinate radar is offline. Repair the affected tower. |
| **Cooldown error** | Wait for the shared cooldown from a quick scan or bringing a radar. A normal ping does not spend it. |
