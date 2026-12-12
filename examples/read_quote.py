"""One local quote. Run without arguments for a synthetic example."""
import argparse
import json
from pathlib import Path
import subprocess
import sys


def read_quote(symbol=None):
    root = Path(__file__).resolve().parent.parent
    choices = (root / folder / "SakuraRssCli.exe" for folder in ("bin", "", "dist"))
    cli = next((path for path in choices if path.is_file()), None)
    if cli is None:
        raise FileNotFoundError("SakuraRssCli.exe が見つかりません。先にビルドしてください。")
    args = ["demo"] if symbol is None else ["quote", symbol]
    result = subprocess.run(
        [str(cli), *args], stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        encoding="utf-8", timeout=15, check=False,
    )
    if result.returncode:
        raise RuntimeError(result.stderr.strip() or f"CLI exit {result.returncode}")
    return json.loads(result.stdout)


if __name__ == "__main__":
    if not sys.stdout.isatty():
        sys.stdout.reconfigure(encoding="utf-8")
    if not sys.stderr.isatty():
        sys.stderr.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description="旧楽天RSSの現在値を1回取得。指定なしでデモ。")
    parser.add_argument("--live", metavar="SYMBOL", help="例 7203.T")
    try:
        quote = read_quote(parser.parse_args().live)
        print(json.dumps(quote, ensure_ascii=False, indent=2))
    except (OSError, RuntimeError, ValueError, subprocess.TimeoutExpired) as exc:
        print(exc, file=sys.stderr)
        sys.exit(1)
