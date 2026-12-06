"""Bundles act-overlay/src into one self-contained page: act-overlay/dist/mytweak-mit-overlay.html.

Usage (from the repo root): python3 -I act-overlay/tools/bundle.py
"""
import os
import re

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = os.path.join(ROOT, 'act-overlay', 'src')
OUT = os.path.join(ROOT, 'act-overlay', 'dist', 'mytweak-mit-overlay.html')


def read(name):
    with open(os.path.join(SRC, name), encoding='utf-8') as f:
        return f.read()


html = read('index.html')


def style(m):
    return '<style>\n' + read(m.group(1)).replace('</', '<\\/') + '</style>'


def script(m):
    # "</" inside a script would end it early; "<\/" means the same in JS strings, regexes and comments.
    return '<script>\n' + read(m.group(1)).replace('</', '<\\/') + '</script>'


html = re.sub(r'<link rel="stylesheet" href="([^"]+)">', style, html)
html = re.sub(r'<script src="([^"]+)"></script>', script, html)
assert 'src="' not in html and 'href="' not in html, 'unbundled reference left'
os.makedirs(os.path.dirname(OUT), exist_ok=True)
with open(OUT, 'w', encoding='utf-8', newline='\n') as f:
    f.write(html)
print(f'{OUT}: {os.path.getsize(OUT)} bytes')
