# Stand-in: our clips are made ahead of time (agent/make_wake_clips.py), so Piper is never used.
def generate_samples(*args, **kwargs):
    raise RuntimeError("clip generation is disabled; clips are pre-made")
