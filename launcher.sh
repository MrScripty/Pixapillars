#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$(readlink -f "${BASH_SOURCE[0]}")")" && pwd)"
GODOT_PROJECT_DIR="${PROJECT_ROOT}/godot"
CS_PROJ="${GODOT_PROJECT_DIR}/Pixapillars.csproj"
TEST_PROJ="${GODOT_PROJECT_DIR}/tests/Pixapillars.Tests.csproj"
MCP_PROJ="${GODOT_PROJECT_DIR}/mcp/Pixapillars.Mcp.csproj"
MCP_DLL="${GODOT_PROJECT_DIR}/mcp/bin/Release/net8.0/Pixapillars.Mcp.dll"
APP_DLL="${GODOT_PROJECT_DIR}/.godot/mono/temp/bin/Debug/Pixapillars.dll"
GODOT_VERSION="4.6.2"
GODOT_NAME="Godot_v${GODOT_VERSION}-stable_mono_linux_x86_64"
GODOT_URL="https://github.com/godotengine/godot/releases/download/${GODOT_VERSION}-stable/${GODOT_NAME}.zip"
# From SHA512-SUMS.txt of that release.
GODOT_SHA512="3f945f0e28a0bb36b8502df28450a9b89080b3e2e90d831a48e89bd8830fc7d6f958e44097400167e2809945ed1e05cd54c42ac0a62bd08c457c0dd9f8307b99"
BUNDLED_GODOT="${PROJECT_ROOT}/redistributable/${GODOT_NAME}/Godot_v${GODOT_VERSION}-stable_mono_linux.x86_64"
USD_FOLDER="${PROJECT_ROOT}/redistributable/usd"
USD_WANTED="${GODOT_PROJECT_DIR}/usd/requirements.txt"
CRISPEN_NEXT_DOOR="${PROJECT_ROOT}/../../creative-media/Crispen/target/release/crispen-rpc"
STATE_ROOT="${PIXAPILLARS_STATE_ROOT:-${PROJECT_ROOT}/.launcher-state/pixapillars}"

usage() {
    cat <<'EOF'
Pixapillars launcher

Usage:
  ./launcher.sh                 Open Pixapillars, building it first when needed
  ./launcher.sh --run [-- ARGS] The same, passing ARGS to Godot
  ./launcher.sh --open FILE     The same, with a USD file as a new scene
  ./launcher.sh --build         Build only
  ./launcher.sh --test          Run the automated tests
  ./launcher.sh --smoke         Start without a window and quit, to check that it runs
  ./launcher.sh --mcp           Let an agent talk to the open app; agents start this
  ./launcher.sh --get-godot     Download Godot into redistributable/ if it isn't there
  ./launcher.sh --get-usd       Install OpenUSD into redistributable/, to open and
                                edit USD files; it needs Python 3.12 or later
  ./launcher.sh --hooks         Check every commit and push you make here
  ./launcher.sh --shortcut      Add Pixapillars to your applications menu
  ./launcher.sh --help

Environment:
  PIXAPILLARS_STATE_ROOT  Where images and settings are kept
                          (default: .launcher-state/pixapillars in this folder)
  PIXAPILLARS_PUMAS_URL   Use the Pumas backend at this address
  PIXAPILLARS_PUMAS_RPC   Use this pumas-rpc program to find Pumas
  PIXAPILLARS_CRISPEN     Use this crispen-rpc program for color grading
                          (default: the one built in the Crispen folder next
                          to this project, or else the one on the PATH)
  PIXAPILLARS_USD         Use this Python, which has OpenUSD, for USD files
                          (default: the one from --get-usd)
  GODOT                   Use this Godot .NET program instead of the bundled one

Exit codes:
  0  success
  1  something failed
  2  wrong usage
EOF
}

fail() {
    printf '[error] %s\n' "$*" >&2
    exit 1
}

require_dotnet() {
    command -v dotnet >/dev/null 2>&1 || fail "The .NET SDK 8.0 or later is needed: https://dotnet.microsoft.com/download"
}

find_godot() {
    local candidate
    for candidate in "${GODOT:-}" "${BUNDLED_GODOT}" godot4 godot; do
        if [[ -n "${candidate}" ]] && command -v "${candidate}" >/dev/null 2>&1; then
            printf '%s\n' "${candidate}"
            return
        fi
    done
    fail "Godot ${GODOT_VERSION} with .NET support is needed. Run ./launcher.sh --get-godot, or set GODOT to its path."
}

get_godot() {
    local folder="${PROJECT_ROOT}/redistributable" download
    if [[ -x "${BUNDLED_GODOT}" ]]; then
        printf 'Godot %s is already there.\n' "${GODOT_VERSION}"
        return
    fi
    mkdir -p "${folder}"
    download="$(mktemp -d "${folder}/.download-XXXXXX")"
    # shellcheck disable=SC2064 # The folder is known now and not when the trap runs.
    trap "rm -rf '${download}'" EXIT
    curl --fail --location --silent --show-error --retry 3 --output "${download}/godot.zip" "${GODOT_URL}" || fail "Godot couldn't be downloaded."
    sha512sum --check --status <<<"${GODOT_SHA512}  ${download}/godot.zip" || fail "The downloaded Godot isn't the expected file."
    unzip -q "${download}/godot.zip" -d "${download}" || fail "Godot couldn't be unpacked."
    [[ ! -e "${folder}/${GODOT_NAME}" ]] || fail "${folder}/${GODOT_NAME} has no Godot in it. Move it away and try again."
    mv "${download}/${GODOT_NAME}" "${folder}/"
    printf 'Godot %s is in %s\n' "${GODOT_VERSION}" "${folder}"
}

has_usd() {
    [[ -x "${USD_FOLDER}/bin/python" ]] && cmp --silent "${USD_WANTED}" "${USD_FOLDER}/installed.txt" \
        && "${USD_FOLDER}/bin/python" -I -c 'import MaterialX, numpy, pxr.Usd' 2>/dev/null
}

get_usd() {
    local candidate python="" folder="${PROJECT_ROOT}/redistributable"
    if has_usd; then
        printf 'OpenUSD is already there.\n'
        return
    fi
    for candidate in python3 python3.14 python3.13 python3.12; do
        if command -v "${candidate}" >/dev/null 2>&1 \
            && "${candidate}" -I -c 'import sys, venv, ensurepip; sys.exit(not (3, 12) <= sys.version_info[:2] <= (3, 14))' 2>/dev/null; then
            python="${candidate}"
            break
        fi
    done
    [[ -n "${python}" ]] || fail "OpenUSD needs Python 3.12, 3.13 or 3.14 with venv. On Debian and Ubuntu: sudo apt install python3-venv"
    [[ ! -e "${USD_FOLDER}" || -f "${USD_FOLDER}/pyvenv.cfg" ]] || fail "${USD_FOLDER} isn't from this launcher. Move it away and try again."
    mkdir -p "${folder}"
    # Made where it will be, since what is in it knows its own place. Without its last file it doesn't count.
    rm -f "${USD_FOLDER}/installed.txt"
    "${python}" -m venv --clear "${USD_FOLDER}" || fail "The folder for OpenUSD couldn't be made."
    "${USD_FOLDER}/bin/python" -I -m pip install --quiet --disable-pip-version-check --no-input --require-hashes --only-binary :all: \
        --requirement "${USD_WANTED}" || fail "OpenUSD couldn't be installed."
    "${USD_FOLDER}/bin/python" -I "${GODOT_PROJECT_DIR}/usd/pixusd" about >/dev/null || fail "OpenUSD was installed but doesn't run."
    cp "${USD_WANTED}" "${USD_FOLDER}/installed.txt"
    printf 'OpenUSD is in %s\n' "${USD_FOLDER}"
}

use_usd() {
    if [[ -z "${PIXAPILLARS_USD:-}" ]] && has_usd; then
        export PIXAPILLARS_USD="${USD_FOLDER}/bin/python"
    fi
}

# Those of the app, and those of the program that reads USD where OpenUSD is.
run_tests() {
    require_dotnet
    use_crispen
    use_usd
    PIXAPILLARS_GODOT="$(find_godot 2>/dev/null)" || printf 'Without Godot, the test of shaders is left out. ./launcher.sh --get-godot gets it.\n'
    export PIXAPILLARS_GODOT
    dotnet run --project "${TEST_PROJ}"
    if [[ -n "${PIXAPILLARS_USD:-}" ]]; then
        "${PIXAPILLARS_USD}" -I -B -W error::ResourceWarning -m unittest discover --start-directory "${GODOT_PROJECT_DIR}/usd/tests" --buffer
    else
        printf 'Without OpenUSD, its tests were left out. ./launcher.sh --get-usd installs it.\n'
    fi
}

hooks() {
    git -C "${PROJECT_ROOT}" config core.hooksPath .githooks || fail "The Git hooks couldn't be set."
    printf 'Commits and pushes made here are checked now.\n'
}

use_crispen() {
    if [[ -z "${PIXAPILLARS_CRISPEN:-}" && -x "${CRISPEN_NEXT_DOOR}" ]]; then
        PIXAPILLARS_CRISPEN="$(readlink -f "${CRISPEN_NEXT_DOOR}")"
        export PIXAPILLARS_CRISPEN
    fi
}

build() {
    require_dotnet
    dotnet build "${CS_PROJ}" --configuration Debug --nologo --verbosity quiet
}

build_mcp() {
    dotnet build "${MCP_PROJ}" --configuration Release --nologo --verbosity quiet
}

# Agents read what this prints, so nothing else may be printed there.
mcp() {
    require_dotnet
    if [[ ! -f "${MCP_DLL}" ]] || [[ -n "$(find "${MCP_PROJ}" "${GODOT_PROJECT_DIR}/mcp/Program.cs" "${GODOT_PROJECT_DIR}/scripts" \
        \( -path "${GODOT_PROJECT_DIR}/scripts/App" -o -path "${GODOT_PROJECT_DIR}/scripts/Ui" \) -prune -o -type f -newer "${MCP_DLL}" -print -quit)" ]]; then
        build_mcp >&2 || fail "The program for agents didn't build."
    fi
    export PIXAPILLARS_STATE_ROOT="${STATE_ROOT}"
    exec dotnet "${MCP_DLL}"
}

is_built() {
    [[ -f "${APP_DLL}" ]] && [[ -z "$(find "${CS_PROJ}" "${GODOT_PROJECT_DIR}/scripts" -newer "${APP_DLL}" -print -quit)" ]]
}

run() {
    local godot
    godot="$(find_godot)"
    if ! is_built; then
        printf 'Building Pixapillars\n'
        build || fail "Pixapillars didn't build."
    fi
    use_crispen
    use_usd
    export PIXAPILLARS_STATE_ROOT="${STATE_ROOT}"
    mkdir -p "${STATE_ROOT}"
    exec "${godot}" --path "${GODOT_PROJECT_DIR}" "$@"
}

smoke() {
    local godot output
    godot="$(find_godot)"
    build || fail "Pixapillars didn't build."
    export PIXAPILLARS_STATE_ROOT
    PIXAPILLARS_STATE_ROOT="$(mktemp -d)"
    trap 'rm -rf "${PIXAPILLARS_STATE_ROOT}"' EXIT
    output="$(timeout 60s "${godot}" --path "${GODOT_PROJECT_DIR}" --headless --quit-after 120 2>&1)" \
        || fail "Pixapillars didn't start: ${output}"
    if grep -qE 'ERROR|Exception' <<<"${output}"; then
        fail "Pixapillars started with errors: ${output}"
    fi
    printf 'Pixapillars starts.\n'
}

shortcut() {
    local folder="${XDG_DATA_HOME:-${HOME}/.local/share}/applications"
    mkdir -p "${folder}"
    cat > "${folder}/pixapillars.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Pixapillars
Comment=Endless walls of images from one prompt
Exec="${PROJECT_ROOT}/launcher.sh"
Icon=${GODOT_PROJECT_DIR}/assets/icon.svg
Terminal=false
Categories=Graphics;
StartupWMClass=Pixapillars
EOF
    printf 'Added %s\n' "${folder}/pixapillars.desktop"
}

ACTION="${1:---run}"
[[ $# -gt 0 ]] && shift
if [[ "${ACTION}" == "--run" ]]; then
    if [[ $# -gt 0 ]]; then
        [[ "$1" == "--" ]] || { usage >&2; exit 2; }
        shift
    fi
    run "$@"
fi

if [[ "${ACTION}" == "--open" ]]; then
    [[ $# -eq 1 ]] || { usage >&2; exit 2; }
    [[ -f "$1" ]] || fail "$1 isn't there."
    run -- "$(realpath --no-symlinks "$1")"
fi

[[ $# -eq 0 ]] || { usage >&2; exit 2; }
case "${ACTION}" in
    --help) usage ;;
    --build)
        build || fail "Pixapillars didn't build."
        build_mcp || fail "The program for agents didn't build."
        ;;
    --mcp) mcp ;;
    --test) run_tests ;;
    --smoke) smoke ;;
    --get-godot) get_godot ;;
    --get-usd) get_usd ;;
    --hooks) hooks ;;
    --shortcut) shortcut ;;
    *) usage >&2; exit 2 ;;
esac
