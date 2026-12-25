#!/usr/bin/env bash
# Copyright (c) Microsoft Corporation.
# SPDX-License-Identifier: MIT
#
# Start HomeApp Vision and optionally connect a running HomeApp container.
set -euo pipefail

usage() {
  echo "Usage: bash vision/setup.sh [homeapp-container-name]"
  echo "       bash vision/setup.sh --network <existing-docker-network> [--bind <host-ipv4>]"
}

start_standalone() {
  local network="$1" bind_address="$2"
  docker network inspect -- "${network}" >/dev/null
  docker build --tag homeapp-vision .
  docker run --detach --name homeapp-vision --network "${network}" \
    --restart unless-stopped --cpus 2 --memory 1g --env VISION_TOKEN \
    --publish "${bind_address}:8000:8000" homeapp-vision
}

main() {
  local homeapp="${1:-}" connected bind_address=127.0.0.1
  case "${homeapp}" in
    -h|--help) usage; return ;;
    --network)
      : "${VISION_TOKEN:?Set VISION_TOKEN before starting Vision}"
      if [[ -z "${2:-}" || "${2:-}" == -* ]] ||
         [[ $# -ne 2 && ( $# -ne 4 || "${3:-}" != --bind ) ]]; then
        usage >&2
        return 1
      fi
      if [[ $# -eq 4 ]]; then
        if [[ ! "$4" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}$ ]]; then
          echo "Expected an IPv4 address for --bind: $4" >&2
          return 1
        fi
        bind_address="$4"
      fi
      cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
      start_standalone "$2" "${bind_address}"
      echo "Host (once ready): http://${bind_address}:8000/health"
      echo "Docker network (once ready): http://homeapp-vision:8000/health"
      return
      ;;
    -*) usage >&2; return 1 ;;
  esac
  if (( $# > 1 )); then
    usage >&2
    return 1
  fi

  cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
  : "${VISION_TOKEN:?Set VISION_TOKEN before starting Vision}"
  if [[ -n "${homeapp}" ]]; then
    if [[ "$(docker inspect --type container -f '{{.State.Running}}' "${homeapp}")" != true ]]; then
      echo "Expected a running HomeApp container: ${homeapp}" >&2
      return 1
    fi
  fi

  if ! docker network ls --format '{{.Name}}' | grep -Fx homeapp-network >/dev/null; then
    docker network create homeapp-network
  fi
  start_standalone homeapp-network "${bind_address}"
  curl -fsS --retry 60 --retry-delay 1 --retry-connrefused --retry-max-time 60 --max-time 5 \
    http://127.0.0.1:8000/health >/dev/null

  if [[ -n "${homeapp}" ]]; then
    connected=$(docker inspect --type container \
      -f '{{if index .NetworkSettings.Networks "homeapp-network"}}yes{{end}}' \
      "${homeapp}")
    if [[ "${connected}" != yes ]]; then
      docker network connect homeapp-network "${homeapp}"
    fi
  fi
  echo "Host: http://127.0.0.1:8000/health"
  echo "Docker network: http://homeapp-vision:8000/health"
}

main "$@"
