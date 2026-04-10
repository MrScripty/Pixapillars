#!/usr/bin/env bash

set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GODOT_PROJECT_DIR="${PROJECT_ROOT}/godot"
GODOT_PROJECT_FILE="${GODOT_PROJECT_DIR}/project.godot"
CS_PROJ="${GODOT_PROJECT_DIR}/Pixapillars.csproj"
TEST_PROJ="${GODOT_PROJECT_DIR}/tests/Pixapillars.Tests.csproj"
REDISTRIBUTABLE_DIR="${PROJECT_ROOT}/redistributable"
BUNDLED_GODOT_DIR="${REDISTRIBUTABLE_DIR}/Godot_v4.6.2-stable_mono_linux_x86_64"
BUNDLED_GODOT_BINARY="${BUNDLED_GODOT_DIR}/Godot_v4.6.2-stable_mono_linux.x86_64"
BUNDLED_GODOT_ARCHIVE="${REDISTRIBUTABLE_DIR}/Godot_v4.6.2-stable_mono_linux_x86_64.zip"
PANTOGRAPH_ROOT="${PIXAPILLARS_PANTOGRAPH_PROJECT_ROOT:-${PROJECT_ROOT}/../../ai-systems/Pantograph}"
PANTOGRAPH_HEADLESS_LIBRARY_DIR="${PIXAPILLARS_PANTOGRAPH_HEADLESS_LIBRARY_DIR:-${PANTOGRAPH_ROOT}/target/debug}"
PUMAS_LIBRARY_ROOT="${PIXAPILLARS_PUMAS_LIBRARY_ROOT:-${PANTOGRAPH_ROOT}/../Pumas-Library}"
LAUNCHER_STATE_ROOT="${PIXAPILLARS_LAUNCHER_STATE_ROOT:-${PROJECT_ROOT}/.launcher-state}"
ISOLATE_STATE="${PIXAPILLARS_LAUNCHER_ISOLATE_STATE:-1}"

ACTION=""
RUN_ARGS=()

log() {
    printf '%s\n' "$*"
}

fail() {
    log "[error] $*"
    exit 1
}

usage() {
    cat <<'EOF'
Pixapillars launcher

Usage:
  ./launcher.sh --help
  ./launcher.sh --install
  ./launcher.sh --build
  ./launcher.sh --build-release
  ./launcher.sh --run [-- <args>]
  ./launcher.sh --run-release [-- <args>]
  ./launcher.sh --test
  ./launcher.sh --release-smoke

Examples:
  ./launcher.sh --install
  ./launcher.sh --build
  ./launcher.sh --run
  ./launcher.sh --run -- --verbose
  ./launcher.sh --test

Exit codes:
  0  success
  1  workflow failure
  2  usage error
EOF
}

setup_managed_state_env() {
    if [[ "${ISOLATE_STATE}" != "1" ]]; then
        log "[state] using host state"
        return
    fi

    mkdir -p "${LAUNCHER_STATE_ROOT}"
    export XDG_STATE_HOME="${LAUNCHER_STATE_ROOT}/xdg-state"
    export XDG_DATA_HOME="${LAUNCHER_STATE_ROOT}/xdg-data"
    export PIXAPILLARS_STATE_ROOT="${LAUNCHER_STATE_ROOT}/pixapillars"
    export DOTNET_CLI_HOME="${LAUNCHER_STATE_ROOT}/dotnet-home"
    export NUGET_PACKAGES="${LAUNCHER_STATE_ROOT}/nuget-packages"
    mkdir -p "${XDG_STATE_HOME}" "${XDG_DATA_HOME}" "${PIXAPILLARS_STATE_ROOT}"
    mkdir -p "${DOTNET_CLI_HOME}" "${NUGET_PACKAGES}"
    log "[state] using isolated state at ${LAUNCHER_STATE_ROOT}"
}

setup_pantograph_env() {
    export PIXAPILLARS_PANTOGRAPH_PROJECT_ROOT="${PANTOGRAPH_ROOT}"
    export PIXAPILLARS_PANTOGRAPH_APP_DATA_DIR="${PIXAPILLARS_PANTOGRAPH_APP_DATA_DIR:-${PIXAPILLARS_STATE_ROOT:-${LAUNCHER_STATE_ROOT}/pixapillars}/pantograph-runtime}"
    export PIXAPILLARS_PANTOGRAPH_OUTPUT_ROOT="${PIXAPILLARS_PANTOGRAPH_OUTPUT_ROOT:-${PIXAPILLARS_PANTOGRAPH_APP_DATA_DIR}}"
    export PIXAPILLARS_PUMAS_LIBRARY_ROOT="${PUMAS_LIBRARY_ROOT}"

    if [[ -f "${PANTOGRAPH_HEADLESS_LIBRARY_DIR}/libpantograph_headless.so" ]]; then
        export LD_LIBRARY_PATH="${PANTOGRAPH_HEADLESS_LIBRARY_DIR}${LD_LIBRARY_PATH:+:${LD_LIBRARY_PATH}}"
        log "[pantograph] using native library from ${PANTOGRAPH_HEADLESS_LIBRARY_DIR}"
    else
        log "[pantograph] native library not found at ${PANTOGRAPH_HEADLESS_LIBRARY_DIR}/libpantograph_headless.so"
        log "[pantograph] build Pantograph's pantograph-uniffi crate or set PIXAPILLARS_PANTOGRAPH_HEADLESS_LIBRARY_DIR"
    fi
}

check_dotnet() {
    command -v dotnet >/dev/null 2>&1
}

install_dotnet() {
    fail "dotnet is required. Install .NET SDK 8.0+ and rerun --install."
}

check_godot() {
    [[ -x "${BUNDLED_GODOT_BINARY}" ]] || command -v godot4 >/dev/null 2>&1 || command -v godot >/dev/null 2>&1
}

install_godot() {
    if [[ -x "${BUNDLED_GODOT_BINARY}" ]]; then
        log "[ok] bundled Godot already extracted at ${BUNDLED_GODOT_BINARY}"
        return
    fi

    if [[ -f "${BUNDLED_GODOT_ARCHIVE}" ]]; then
        command -v unzip >/dev/null 2>&1 || fail "unzip is required to extract bundled Godot."
        log "[install] extracting bundled Godot from ${BUNDLED_GODOT_ARCHIVE}"
        unzip -o "${BUNDLED_GODOT_ARCHIVE}" -d "${REDISTRIBUTABLE_DIR}" >/dev/null
        chmod +x "${BUNDLED_GODOT_BINARY}"
        [[ -x "${BUNDLED_GODOT_BINARY}" ]] || fail "bundled Godot extraction completed but binary is still missing"
        log "[done] bundled Godot ready at ${BUNDLED_GODOT_BINARY}"
        return
    fi

    fail "Godot 4 with .NET support is required. Install it or add the bundled binary under ${REDISTRIBUTABLE_DIR}."
}

check_project_files() {
    [[ -f "${GODOT_PROJECT_FILE}" ]] || fail "missing ${GODOT_PROJECT_FILE}"
    [[ -f "${CS_PROJ}" ]] || fail "missing ${CS_PROJ}"
}

godot_cmd() {
    if [[ -x "${BUNDLED_GODOT_BINARY}" ]]; then
        printf '%s\n' "${BUNDLED_GODOT_BINARY}"
        return
    fi

    if command -v godot4 >/dev/null 2>&1; then
        printf '%s\n' "godot4"
    else
        printf '%s\n' "godot"
    fi
}

restore_dotnet() {
    dotnet restore "${CS_PROJ}"
}

build_debug() {
    dotnet build "${CS_PROJ}" --configuration Debug
}

build_release() {
    dotnet build "${CS_PROJ}" --configuration Release
}

run_godot_editorless() {
    local cmd
    cmd="$(godot_cmd)"
    exec "${cmd}" --path "${GODOT_PROJECT_DIR}" "${RUN_ARGS[@]}"
}

release_smoke() {
    build_release
    local cmd
    cmd="$(godot_cmd)"
    timeout 15s "${cmd}" --path "${GODOT_PROJECT_DIR}" --headless --quit-after 2 >/dev/null 2>&1 || {
        fail "release smoke failed"
    }
}

run_tests() {
    dotnet run --project "${TEST_PROJ}"
}

if [[ $# -eq 0 ]]; then
    usage
    exit 2
fi

while [[ $# -gt 0 ]]; do
    case "$1" in
        --help|--install|--build|--build-release|--run|--run-release|--test|--release-smoke)
            if [[ -n "${ACTION}" ]]; then
                usage
                exit 2
            fi
            ACTION="$1"
            shift
            ;;
        --)
            shift
            RUN_ARGS=("$@")
            break
            ;;
        *)
            usage
            exit 2
            ;;
    esac
done

case "${ACTION}" in
    --help)
        usage
        exit 0
        ;;
    --install)
        if check_dotnet; then
            log "[ok] dotnet already satisfied"
        else
            log "[install] dotnet missing"
            install_dotnet
        fi
        if check_godot; then
            log "[ok] godot already satisfied"
        else
            log "[install] godot missing"
            install_godot
        fi
        check_project_files
        setup_managed_state_env
        setup_pantograph_env
        log "[install] restoring C# project dependencies"
        restore_dotnet
        log "[done] project dependencies restored"
        ;;
    --build)
        check_dotnet || fail "dotnet is required for --build"
        check_project_files
        setup_managed_state_env
        setup_pantograph_env
        build_debug
        ;;
    --build-release)
        check_dotnet || fail "dotnet is required for --build-release"
        check_project_files
        setup_managed_state_env
        setup_pantograph_env
        build_release
        ;;
    --run)
        check_godot || fail "godot is required for --run"
        check_project_files
        setup_managed_state_env
        setup_pantograph_env
        run_godot_editorless
        ;;
    --run-release)
        check_godot || fail "godot is required for --run-release"
        check_project_files
        setup_managed_state_env
        setup_pantograph_env
        run_godot_editorless
        ;;
    --test)
        check_dotnet || fail "dotnet is required for --test"
        check_project_files
        setup_managed_state_env
        setup_pantograph_env
        run_tests
        ;;
    --release-smoke)
        check_dotnet || fail "dotnet is required for --release-smoke"
        check_godot || fail "godot is required for --release-smoke"
        check_project_files
        setup_managed_state_env
        setup_pantograph_env
        release_smoke
        ;;
    *)
        usage
        exit 2
        ;;
esac
