#!/usr/bin/env bash
# MyCrowSoft Installer — https://mycrowsoft.dev
# Usage: curl -fsSL https://mycrowsoft.dev/install.sh | bash
set -euo pipefail

VERSION="${MYCROWSOFT_VERSION:-latest}"
INSTALL_DIR="${MYCROWSOFT_INSTALL_DIR:-$HOME/.mycrowsoft/bin}"

echo ""
echo "  🐦‍⬛  MyCrowSoft Installer"
echo "  ═══════════════════════════"
echo ""

# Check prerequisites
check_dotnet() {
    if command -v dotnet &>/dev/null; then
        local ver=$(dotnet --version 2>/dev/null)
        local major=$(echo "$ver" | cut -d. -f1)
        if [ "$major" -ge 9 ]; then
            echo "  ✅ .NET $ver found"
            return 0
        fi
    fi
    echo "  ❌ .NET 9+ required"
    echo "     Install from: https://dotnet.microsoft.com/download"
    return 1
}

# Detect OS
detect_os() {
    case "$(uname -s)" in
        Linux*)  echo "linux" ;;
        Darwin*) echo "macos" ;;
        MINGW*|MSYS*|CYGWIN*) echo "windows" ;;
        *) echo "unknown" ;;
    esac
}

OS=$(detect_os)
echo "  Platform: $OS ($(uname -m))"

# Check .NET
if ! check_dotnet; then
    echo ""
    echo "  Installing .NET 9..."
    if [ "$OS" = "linux" ]; then
        curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 9.0
        export PATH="$HOME/.dotnet:$PATH"
    elif [ "$OS" = "macos" ]; then
        if command -v brew &>/dev/null; then
            brew install dotnet@9
        else
            curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 9.0
            export PATH="$HOME/.dotnet:$PATH"
        fi
    fi
fi

# Install MyCrowSoft as .NET global tool
echo ""
echo "  Installing MyCrowSoft..."
dotnet tool install -g mycrowsoft 2>/dev/null || dotnet tool update -g mycrowsoft

# Verify installation
if command -v mycrowsoft &>/dev/null; then
    echo ""
    echo "  ✅ MyCrowSoft installed successfully!"
    echo ""
    echo "  Get started:"
    echo "    mycrowsoft onboard          # Interactive setup"
    echo "    mycrowsoft gateway           # Start the Gateway"
    echo "    mycrowsoft agent -m 'hello'  # Chat with your crow"
    echo "    mycrowsoft doctor            # Check configuration"
    echo ""
    echo "  🐦‍⬛ CAW!"
else
    echo ""
    echo "  ⚠️  Install completed but 'mycrowsoft' not found in PATH."
    echo "     You may need to add ~/.dotnet/tools to your PATH:"
    echo "     export PATH=\"\$HOME/.dotnet/tools:\$PATH\""
fi
