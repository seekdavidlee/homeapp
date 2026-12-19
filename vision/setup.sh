#!/usr/bin/env bash
# Copyright (c) Microsoft Corporation.
# SPDX-License-Identifier: MIT
#
# Start HomeApp Vision and optionally connect a running HomeApp container.
set -euo pipefail

usage() {
  echo "Usage: bash vision/setup.sh [homeapp-container-name]"
}

main() {
  local homeapp="${1:-}" connected
  case "${homeapp}" in
    -h|--help) usage; return ;;
    -*) usage >&2; return 1 ;;
  esac
  if (( $# > 1 )); then
    usage >&2
    return 1
  fi

  cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
  docker compose version
  if [[ -n "${homeapp}" ]]; then
    if [[ "$(docker inspect --type container -f '{{.State.Running}}' "${homeapp}")" != true ]]; then
      echo "Expected a running HomeApp container: ${homeapp}" >&2
      return 1
    fi
  fi

  if ! docker network ls --format '{{.Name}}' | grep -Fx homeapp-network >/dev/null; then
    docker network create homeapp-network
  fi
  docker compose up --build --wait --wait-timeout 60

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
