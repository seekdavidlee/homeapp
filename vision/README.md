# HomeApp Vision

Vision is an optional Python container. It checks library availability and
network connectivity only. It does not analyze cameras or trigger HomeApp
actions. No camera credentials or model downloads are needed.

Use an Ubuntu host with Docker Engine, permission to run Docker, `curl` and
port 8000 available. Run commands from the **repository root**. Choose one
setup method; both use the container name `homeapp-vision`.

## Manual Docker setup

Build the image locally. Create the shared network only if it doesn't already
exist (check with `docker network ls`):

```bash
docker build --tag homeapp-vision ./vision
docker network create homeapp-network
```

Start the container:

```bash
docker run --detach --name homeapp-vision \
  --network homeapp-network --restart unless-stopped \
  --cpus 2 --memory 1g \
  --publish 127.0.0.1:8000:8000 \
  homeapp-vision
```

To use the setup script instead of the build and run commands with an
existing network, run `bash vision/setup.sh --network homeapp-network`.
This mode starts Vision without waiting for health.

If HomeApp is running on another Docker network, optionally attach it
without changing its published ports. Replace `homeapp` with its container
name and repeat after recreating HomeApp:

```bash
docker network connect homeapp-network homeapp
```

To update a manually started container, run `docker stop homeapp-vision`
and `docker rm homeapp-vision`, then repeat the build and run commands.
Keep the existing network.

## Docker Compose alternative

With Docker Compose v2.20 or newer, the script creates or reuses the network,
builds Vision and waits for health:

```bash
bash vision/setup.sh
```

Use `bash vision/setup.sh homeapp` instead to also connect a running HomeApp
container. Rerun after updates or after recreating HomeApp. To remove the
Compose service but keep the network, run `docker compose -f vision/compose.yaml down`.

## Verify connectivity

On the Docker host:

```bash
curl -fsS --retry 12 --retry-connrefused http://127.0.0.1:8000/health
```

From a temporary container on the shared network:

```bash
docker run --rm --network homeapp-network curlimages/curl -fsS http://homeapp-vision:8000/health
```

Expect `status` to be `healthy`, with versions for PyAV, OpenCV, NumPy and
ONNX Runtime plus the available inference providers. If startup fails,
check `docker logs homeapp-vision`.

Vision has no authentication. Keep the default loopback binding for local
use, including SSH sessions. For testing from another machine on a trusted
LAN, start the standalone container with the host's LAN IPv4 address instead:

```bash
bash vision/setup.sh --network homeapp-network --bind 192.168.1.50
```

Replace the example address and check `http://192.168.1.50:8000/health`
from the other machine. Restrict access to trusted clients and never forward
the port to the internet.
