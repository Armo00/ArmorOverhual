"""Fail-fast staging pipeline. Never installs files or edits the input craft."""
import argparse
import subprocess
import sys
from pathlib import Path

if __name__=='__main__':
    ap=argparse.ArgumentParser(); ap.add_argument('template',type=Path); args=ap.parse_args()
    tools=Path(__file__).resolve().parent
    for script,arguments in [('build.py',[]),('samples.py',[]),('calibrate.py',[str(args.template.resolve())]),('verify.py',[]),('report.py',[])]:
        subprocess.run([sys.executable,str(tools/script),*arguments],check=True)
