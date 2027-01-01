#!/bin/bash
# try_ear.sh "release:<tag> <file.onnx> [more.onnx]" [folder] : puts models that aren't in Bolt yet in place for an exam on GitHub's PCs.
# notice*.onnx is the always-on listener; a big one is a first ear, which works together with the one that is there; a small one replaces that.
# judge*.onnx is the judge of doubtful wakes, and always goes to agent/models.
# With a folder the others go there instead, as ear.onnx and notice.onnx (mine_talk.py).
set -e
case "$1" in
  release:*) read -r tag files <<< "${1#release:}"; for f in $files; do gh release download "$tag" -R "$GITHUB_REPOSITORY" -p "$f" -D tried --clobber; done;;
  *) mkdir -p tried; cp $1 tried/;;
esac
for f in tried/*.onnx; do
  case "$(basename "$f")" in judge*) cp "$f" agent/models/hey_bolt_judge.onnx; continue;; esac
  case "$(basename "$f")" in
    notice*) to=hey_bolt.onnx; other=notice.onnx;;
    *) to=hey_bolt_ear$([ "$(stat -c %s "$f")" -gt 5000000 ] && echo 2).onnx; other=ear.onnx;;
  esac
  if [ -n "$2" ]; then mkdir -p "$2"; cp "$f" "$2/$other"; else cp "$f" "agent/models/$to"; fi
done
ls -l ${2:-agent/models}/*.onnx
