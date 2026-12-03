"""Contact sheet of a clip: frames at even times, for checking a take. python sheet.py NAME [count] -> sheet-NAME.png"""
import subprocess, sys, pathlib, io
import imageio_ffmpeg
from PIL import Image
name = sys.argv[1]; n = int(sys.argv[2]) if len(sys.argv) > 2 else 6
mp4 = pathlib.Path(__file__).resolve().parents[2] / 'docs/help/media' / f'{name}.mp4'
ff = imageio_ffmpeg.get_ffmpeg_exe()
dur = float(subprocess.run([ff, '-i', str(mp4)], capture_output=True, text=True).stderr.split('Duration: ')[1].split(',')[0].split(':')[-1])
frames = []
for i in range(n):
    t = dur * (i + 0.5) / n
    png = subprocess.run([ff, '-loglevel', 'error', '-ss', f'{t:.2f}', '-i', str(mp4), '-frames:v', '1', '-f', 'image2pipe', '-c:v', 'png', '-'], capture_output=True).stdout
    im = Image.open(io.BytesIO(png)); im.thumbnail((640, 640)); frames.append(im)
cols = 2 if frames[0].width > frames[0].height else 4
rows = (n + cols - 1) // cols
w, h = frames[0].size
sheet = Image.new('RGB', (cols * w, rows * h), 'white')
for i, f in enumerate(frames): sheet.paste(f, ((i % cols) * w, (i // cols) * h))
sheet.save(pathlib.Path(__file__).parent / f'sheet-{name}.png')
