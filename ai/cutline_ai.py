"""Cutline AI helper (local GPU). Optional component: needs Python 3 + torch, transformers, pillow, numpy.

  segment <video> <mask.mkv> <track.json> [--prompt "a person."] [--max 3]
      Finds the object with Grounding DINO, then tracks its mask through the video with SAM 2.1.
      Mask: gray ffv1 video (255 = object). Track: per-frame box, center and head point (0-1).
  transcribe <video|audio> <words.json> [--lang tr]
      Word-timed transcript with Whisper large-v3-turbo.

Models come from the Hugging Face cache (downloaded on first use). Cutline sets HF_HUB_OFFLINE=1 once they are cached.
ffmpeg: CUTLINE_FFMPEG / CUTLINE_FFPROBE environment variables (set by Cutline), otherwise ..\ffmpeg\ next to this script.
"""
import os, sys, json, subprocess, argparse, time

os.environ.setdefault("TOKENIZERS_PARALLELISM", "false")

HERE = os.path.dirname(os.path.abspath(__file__))
FFMPEG = os.environ.get("CUTLINE_FFMPEG") or os.path.join(HERE, "..", "ffmpeg", "ffmpeg.exe")
FFPROBE = os.environ.get("CUTLINE_FFPROBE") or os.path.join(HERE, "..", "ffmpeg", "ffprobe.exe")


def log(msg):
    print(msg, flush=True)


def probe(path):
    out = subprocess.run([FFPROBE, "-v", "error", "-select_streams", "v:0", "-show_entries",
                          "stream=width,height,avg_frame_rate:format=duration", "-of", "json", path],
                         capture_output=True, text=True).stdout
    j = json.loads(out)
    s = j["streams"][0]
    num, den = (s.get("avg_frame_rate") or "30/1").split("/")
    fps = float(num) / float(den) if float(den) else 30.0
    return int(s["width"]), int(s["height"]), fps, float(j["format"].get("duration", 0))


def read_frames(path, w, h):
    """Reads frames as RGB numpy arrays (ffmpeg applies the rotation metadata)."""
    import numpy as np
    p = subprocess.Popen([FFMPEG, "-v", "error", "-i", path, "-vf", f"scale={w}:{h}", "-f", "rawvideo",
                          "-pix_fmt", "rgb24", "pipe:1"], stdout=subprocess.PIPE)
    size = w * h * 3
    frames = []
    while True:
        b = p.stdout.read(size)
        if len(b) < size:
            break
        frames.append(np.frombuffer(b, np.uint8).reshape(h, w, 3))
    p.wait()
    return frames


def cmd_segment(a):
    import numpy as np, torch
    from PIL import Image
    from transformers import AutoProcessor, AutoModelForZeroShotObjectDetection, Sam2VideoModel, Sam2VideoProcessor

    dev = "cuda" if torch.cuda.is_available() else "cpu"
    W, H, fps, dur = probe(a.video)
    # SAM 2 works at 1024 internally: shrink frames to at most 720 px on the long side (memory)
    k = min(1.0, 720.0 / max(W, H))
    w, h = max(2, int(round(W * k / 2)) * 2), max(2, int(round(H * k / 2)) * 2)
    t0 = time.time()
    frames = read_frames(a.video, w, h)
    n = len(frames)
    if n == 0:
        raise SystemExit("Could not read frames")
    log(f"frames {n} ({w}x{h}), {time.time() - t0:.1f} s")

    # 1) scene cuts: each shot is detected and tracked separately (the person may change)
    small = [np.asarray(Image.fromarray(f).convert("L").resize((64, 64)), np.float32) for f in frames]
    cuts = [0] + [i for i in range(1, n) if np.abs(small[i] - small[i - 1]).mean() > 28] + [n]
    shots = [(cuts[i], cuts[i + 1]) for i in range(len(cuts) - 1) if cuts[i + 1] - cuts[i] > 0]
    log(f"shots: {len(shots)}")

    dproc = AutoProcessor.from_pretrained("IDEA-Research/grounding-dino-base")
    det = AutoModelForZeroShotObjectDetection.from_pretrained("IDEA-Research/grounding-dino-base").to(dev)

    def detect(fi):
        img = Image.fromarray(frames[fi])
        inp = dproc(images=img, text=a.prompt, return_tensors="pt").to(dev)
        with torch.no_grad():
            out = det(**inp)
        try:
            res = dproc.post_process_grounded_object_detection(out, inp.input_ids, threshold=a.threshold, text_threshold=0.25, target_sizes=[(h, w)])[0]
        except TypeError:
            res = dproc.post_process_grounded_object_detection(out, inp.input_ids, box_threshold=a.threshold, text_threshold=0.25, target_sizes=[(h, w)])[0]
        bx = [[float(v) for v in b] for b in res["boxes"]]
        bx.sort(key=lambda b: -(b[2] - b[0]) * (b[3] - b[1]))
        return bx[: a.max]

    plan = []   # (shot start, shot end, frame where found, boxes)
    for s0, s1 in shots:
        step = max(1, (s1 - s0) // 6)
        for fi in range(s0, s1, step):
            b = detect(fi)
            if b:
                plan.append((s0, s1, fi, b)); break
    del det
    torch.cuda.empty_cache()
    log(f"shots found: {len(plan)}/{len(shots)}")

    masks = np.zeros((n, h, w), np.uint8)
    if plan:
        model = Sam2VideoModel.from_pretrained("facebook/sam2.1-hiera-large").to(dev, dtype=torch.bfloat16)
        proc = Sam2VideoProcessor.from_pretrained("facebook/sam2.1-hiera-large")
        for s0, s1, fi, boxes in plan:
            box_px = max(1.0, sum((bb[2] - bb[0]) * (bb[3] - bb[1]) for bb in boxes))
            sess = proc.init_video_session(video=frames[s0:s1], inference_device=dev, dtype=torch.bfloat16)
            ids = list(range(1, len(boxes) + 1))
            proc.add_inputs_to_inference_session(inference_session=sess, frame_idx=fi - s0, obj_ids=ids, input_boxes=[[b for b in boxes]])
            with torch.no_grad(), torch.autocast(dev, dtype=torch.bfloat16):
                model(inference_session=sess, frame_idx=fi - s0)
                runs = [False, True] if fi > s0 else [False]
                for rev in runs:
                    it = model.propagate_in_video_iterator(sess, reverse=True) if rev else model.propagate_in_video_iterator(sess)
                    for o in it:
                        m = proc.post_process_masks([o.pred_masks], original_sizes=[[h, w]], binarize=True)[0]
                        mm = (m.any(dim=0).squeeze().float().cpu().numpy() > 0.5)
                        # a mask that shrinks to a tiny part of the box = lost (hand, arm etc.)
                        if mm.sum() < 0.15 * box_px:
                            mm[:] = False
                        masks[s0 + o.frame_idx] = np.where(mm, 255, 0).astype(np.uint8)
            del sess
            torch.cuda.empty_cache()
        log(f"mask ready, {time.time() - t0:.1f} s")

    # 2) mask video (original size, softened edge)
    enc = subprocess.Popen([FFMPEG, "-y", "-v", "error", "-f", "rawvideo", "-pix_fmt", "gray", "-s", f"{w}x{h}", "-r", f"{fps}",
                            "-i", "pipe:0", "-vf", f"scale={W}:{H}:flags=bicubic,gblur=sigma=1.2", "-c:v", "ffv1", "-pix_fmt", "gray", a.mask],
                           stdin=subprocess.PIPE)
    for m in masks:
        enc.stdin.write(m.tobytes())
    enc.stdin.close()
    enc.wait()

    # 3) tracking data
    track = []
    last = None
    for m in masks:
        ys, xs = np.nonzero(m)
        if len(xs) < 20:
            track.append(last)
            continue
        x0, x1, y0, y1 = xs.min(), xs.max(), ys.min(), ys.max()
        band = ys < y0 + 0.16 * (y1 - y0 + 1)
        hx = xs[band].mean() if band.any() else (x0 + x1) / 2
        hy = y0 + 0.09 * (y1 - y0)
        last = {"x0": x0 / w, "y0": y0 / h, "x1": x1 / w, "y1": y1 / h, "cx": xs.mean() / w, "cy": ys.mean() / h,
                "hx": hx / w, "hy": hy / h, "area": len(xs) / (w * h)}
        track.append(last)
    # fill leading gaps with the first detection
    first = next((t for t in track if t), None)
    track = [t or first for t in track]
    with open(a.track, "w", encoding="utf-8") as f:
        json.dump({"fps": fps, "w": W, "h": H, "frames": track}, f)
    log(f"DONE {n} frames, {time.time() - t0:.1f} s")


def cmd_transcribe(a):
    import numpy as np, torch
    from transformers import pipeline
    raw = subprocess.run([FFMPEG, "-v", "error", "-i", a.input, "-vn", "-ac", "1", "-ar", "16000", "-f", "f32le", "pipe:1"],
                         capture_output=True).stdout
    audio = np.frombuffer(raw, np.float32).copy()
    if audio.size == 0:
        raise SystemExit("No audio")
    dev = "cuda" if torch.cuda.is_available() else "cpu"
    asr = pipeline("automatic-speech-recognition", model="openai/whisper-large-v3-turbo",
                   dtype=torch.float16 if dev == "cuda" else torch.float32, device=dev)
    gk = {"task": "transcribe"}
    if a.lang:
        gk["language"] = a.lang
    res = asr({"raw": audio, "sampling_rate": 16000}, return_timestamps="word", chunk_length_s=30, batch_size=8, generate_kwargs=gk)
    words = []
    for c in res.get("chunks", []):
        s, e = c["timestamp"]
        if s is None:
            continue
        words.append({"w": c["text"].strip(), "s": float(s), "e": float(e if e is not None else s + 0.3)})
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump({"text": res.get("text", ""), "words": words}, f, ensure_ascii=False)
    log(f"DONE {len(words)} words")


def main():
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    s = sub.add_parser("segment"); s.add_argument("video"); s.add_argument("mask"); s.add_argument("track")
    s.add_argument("--prompt", default="a person."); s.add_argument("--max", type=int, default=3); s.add_argument("--threshold", type=float, default=0.32)
    t = sub.add_parser("transcribe"); t.add_argument("input"); t.add_argument("out"); t.add_argument("--lang", default="tr")
    a = ap.parse_args()
    {"segment": cmd_segment, "transcribe": cmd_transcribe}[a.cmd](a)


if __name__ == "__main__":
    main()
