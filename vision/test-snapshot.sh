#!/usr/bin/env bash
set -euo pipefail

if (( $# > 1 )); then
  echo "Usage: bash vision/test-snapshot.sh [snapshot.jpg]" >&2
  exit 1
fi

snapshot="${1:-$HOME/camera-test.jpg}"
if [[ ! -s "$snapshot" || ! -r "$snapshot" ]]; then
  echo "Expected a readable, nonempty snapshot: $snapshot" >&2
  exit 1
fi

container=homeapp-vision
model=/tmp/yolo11n-640-nms.onnx
directory="$(dirname -- "$snapshot")"
output="$directory/camera-detected.jpg"
if [[ "$snapshot" -ef "$output" ]]; then
  echo "Choose a snapshot other than the output file: $output" >&2
  exit 1
fi
script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
docker exec "$container" python -c 'import cv2, numpy, onnxruntime'

umask 077
work="$(mktemp -d -- "$directory/.vision-test.XXXXXXXX")"
trap 'rm -f "$work/model.onnx" "$work/result.jpg"; rmdir "$work"' EXIT

if ! docker exec "$container" test -s "$model"; then
  echo "Exporting pretrained YOLO11n (first run per Vision container)..."
  docker run --rm ultralytics/ultralytics:8.3.228-cpu sh -ec '
    pip install --no-cache-dir onnx==1.19.1 >&2
    yolo export model=yolo11n.pt format=onnx imgsz=640 opset=17 \
      simplify=False nms=True device=cpu >&2
    cat yolo11n.onnx
  ' > "$work/model.onnx"
  chmod 644 "$work/model.onnx"
  docker cp "$work/model.onnx" "$container:$model"
fi

docker exec -i "$container" python -c "$(cat "$script_dir/detect_snapshot.py")" \
  "$model" < "$snapshot" > "$work/result.jpg"
if [[ $EUID -eq 0 && -n "${SUDO_UID:-}" && -n "${SUDO_GID:-}" ]]; then
  chown "$SUDO_UID:$SUDO_GID" "$work/result.jpg"
fi
mv -fT -- "$work/result.jpg" "$output"
echo "Saved $output"
