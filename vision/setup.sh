#!/usr/bin/env bash
# Copyright (c) Microsoft Corporation.
# SPDX-License-Identifier: MIT
#
# Start HomeApp Vision and optionally connect a running HomeApp container.
set -euo pipefail
set +x

usage() {
  echo "Usage: bash vision/setup.sh [homeapp-container-name | --network <existing-docker-network>] [--expose | --bind <host-ipv4>]"
}

is_ipv4() {
  local LC_ALL=C octet='(0|[1-9][0-9]?|1[0-9]{2}|2[0-4][0-9]|25[0-5])'
  [[ "$1" =~ ^(${octet}\.){3}${octet}$ ]]
}

detect_host_ipv4() {
  local route address i
  local -a fields
  if ! command -v ip >/dev/null || ! route=$(ip -4 route get 1.1.1.1); then
    echo "Could not detect the host IPv4 address. Install iproute2 and check the default route, or use --bind <host-ipv4>." >&2
    return 1
  fi
  read -r -a fields <<< "${route}"
  for ((i = 0; i + 1 < ${#fields[@]}; i++)); do
    if [[ "${fields[i]}" == src ]]; then
      address="${fields[i+1]}"
      if is_ipv4 "${address}" && [[ "${address}" != 127.* && "${address}" != 0.0.0.0 ]]; then
        printf '%s\n' "${address}"
        return
      fi
    fi
  done
  echo "Could not detect a non-loopback host IPv4 address. Use --bind <host-ipv4>." >&2
  return 1
}

prepare_token() {
  local token_file="${XDG_CONFIG_HOME:-${HOME}/.config}/homeapp-vision/token" LC_ALL=C
  if [[ -z "${VISION_TOKEN:-}" ]]; then
    local dir="${token_file%/*}"
    mkdir -p -m 700 -- "${dir}"
    if [[ ! -e "${token_file}" ]]; then
      VISION_TOKEN=$(openssl rand -hex 32)
      (umask 077; set -C; printf '%s\n' "${VISION_TOKEN}" > "${token_file}")
    fi
    if [[ ! -f "${token_file}" || -L "${token_file}" || ! -O "${token_file}" ]]; then
      echo "Expected a private token file owned by this user: ${token_file}" >&2
      return 1
    fi
    chmod 600 -- "${token_file}"
    VISION_TOKEN=$(<"${token_file}")
    echo "Vision token file: ${token_file}"
  fi
  if [[ ! "${VISION_TOKEN}" =~ ^[!-~]{32,256}$ ]]; then
    echo "Expected a Vision token of 32-256 printable non-space ASCII characters." >&2
    return 1
  fi
}

show_vision_error() {
  local line
  {
    echo "Vision $1 failed."
    docker inspect --type container --format \
      'Status={{.State.Status}} ExitCode={{.State.ExitCode}} OOMKilled={{.State.OOMKilled}} Restarts={{.RestartCount}} Error={{.State.Error}}' \
      homeapp-vision || echo "Could not inspect homeapp-vision."
    echo "Recent homeapp-vision logs:"
    docker logs --tail 50 homeapp-vision || echo "Could not read homeapp-vision logs."
  } 2>&1 | while IFS= read -r line || [[ -n "${line}" ]]; do
    printf '%s\n' "${line//"${VISION_TOKEN}"/[redacted]}" >&2
  done
}

start_vision() {
  local network="$1" bind_address="$2" existing running
  docker network inspect -- "${network}" >/dev/null
  docker build --tag homeapp-vision .
  existing=$(docker container ls --all --filter 'name=^/homeapp-vision$' --format '{{.ID}}')
  if [[ -n "${existing}" ]]; then
    running=$(docker inspect --type container -f '{{.State.Running}}' "${existing}")
    if [[ "${running}" == true ]]; then
      docker stop "${existing}"
    fi
    docker rm "${existing}"
  fi
  if ! VISION_TOKEN="${VISION_TOKEN}" docker run --detach --name homeapp-vision --network "${network}" \
    --restart unless-stopped --cpus 2 --memory 1g --env VISION_TOKEN \
    --publish "${bind_address}:8000:8000" homeapp-vision; then
    show_vision_error "container startup"
    return 1
  fi
  if ! curl --noproxy '*' -fsS --retry 60 --retry-delay 1 --retry-all-errors --retry-max-time 60 --max-time 5 \
    "http://${bind_address}:8000/health" >/dev/null; then
    show_vision_error "health check"
    return 1
  fi
  echo "Vision healthy: http://${bind_address}:8000/health"
  echo "Docker network: http://homeapp-vision:8000/health"
  if [[ -t 1 ]]; then
    printf 'Vision token (copy into HomeApp): %s\n' "${VISION_TOKEN}"
  fi
}

main() {
  local homeapp="" connected bind_address=127.0.0.1 network=homeapp-network
  local custom_network=false binding="" expose=false
  while (( $# )); do
    case "$1" in
      -h|--help) usage; return ;;
      --network)
        if [[ "${custom_network}" == true || -z "${2:-}" || "${2:-}" == -* ]]; then
          usage >&2; return 1
        fi
        network="$2"
        custom_network=true
        shift 2
        ;;
      --expose)
        if [[ -n "${binding}" ]]; then usage >&2; return 1; fi
        binding=expose
        expose=true
        shift
        ;;
      --bind)
        if [[ -n "${binding}" ]] || ! is_ipv4 "${2:-}"; then
          echo "Expected --bind <host-ipv4> (octets 0-255, no leading zeroes), without another bind option." >&2
          return 1
        fi
        binding=bind
        bind_address="$2"
        shift 2
        ;;
      -*)
        usage >&2; return 1
        ;;
      *)
        if [[ -n "${homeapp}" || "$1" == homeapp-vision ]]; then usage >&2; return 1; fi
        homeapp="$1"
        shift
        ;;
    esac
  done
  if [[ "${custom_network}" == true && -n "${homeapp}" ]]; then usage >&2; return 1; fi
  if [[ "${expose}" == true ]]; then
    bind_address=$(detect_host_ipv4)
    echo "Exposing Vision on host IPv4 address: ${bind_address}:8000"
  fi

  cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
  command -v curl >/dev/null || { echo "Install curl to check Vision health." >&2; return 1; }
  prepare_token
  if [[ -n "${homeapp}" ]]; then
    if [[ "$(docker inspect --type container -f '{{.State.Running}}' "${homeapp}")" != true ]]; then
      echo "Expected a running HomeApp container: ${homeapp}" >&2
      return 1
    fi
  fi

  if [[ "${custom_network}" != true ]] && ! docker network ls --format '{{.Name}}' | grep -Fx homeapp-network >/dev/null; then
    docker network create homeapp-network
  fi
  start_vision "${network}" "${bind_address}"

  if [[ -n "${homeapp}" ]]; then
    connected=$(docker inspect --type container \
      -f '{{if index .NetworkSettings.Networks "homeapp-network"}}yes{{end}}' \
      "${homeapp}")
    if [[ "${connected}" != yes ]]; then
      docker network connect homeapp-network "${homeapp}"
    fi
  fi
}

main "$@"
