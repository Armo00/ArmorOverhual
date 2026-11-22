from dataclasses import dataclass, field
from pathlib import Path
import re

@dataclass
class Node:
    name: str
    values: list = field(default_factory=list)
    nodes: list = field(default_factory=list)

    def get(self, key, default=None):
        return next((v for k, v in self.values if k == key), default)

    def set(self, key, value):
        self.values = [(k, v) for k, v in self.values if k != key]
        self.values.append((key, str(value)))
        return self

    def add(self, node_name, **values):
        n = Node(node_name, [(k, str(v)) for k, v in values.items()])
        self.nodes.append(n)
        return n

    def children(self, name):
        return [n for n in self.nodes if n.name == name]

    def module(self, name):
        return next((n for n in self.nodes if n.name == 'MODULE' and n.get('name') == name), None)

    def dump(self, depth=0):
        pad = '    ' * depth
        lines = [] if self.name == '__root__' else [pad+self.name, pad+'{']
        inner = depth if self.name == '__root__' else depth+1
        lines += ['    '*inner + k+' = '+v for k, v in self.values]
        for n in self.nodes:
            lines += n.dump(inner).splitlines()
        if self.name != '__root__':
            lines.append(pad+'}')
        return '\n'.join(lines)+'\n'

def parse(text):
    root = Node('__root__')
    stack, pending = [root], None
    for raw in text.splitlines():
        line = raw.split('//', 1)[0].strip()
        if not line:
            continue
        for token in re.split(r'([{}])', line):
            token = token.strip()
            if not token:
                continue
            if token == '{':
                if pending is None:
                    raise ValueError('Opening brace without node name')
                n = Node(pending)
                stack[-1].nodes.append(n)
                stack.append(n)
                pending = None
            elif token == '}':
                if pending is not None or len(stack) == 1:
                    raise ValueError('Invalid closing brace')
                stack.pop()
            elif '=' in token:
                key, value = token.split('=', 1)
                stack[-1].values.append((key.strip(), value.strip()))
            else:
                if pending is not None:
                    raise ValueError('Consecutive node names: '+pending+' / '+token)
                pending = token
    if len(stack) != 1 or pending is not None:
        raise ValueError('Unclosed node')
    return root

def read(path):
    return parse(Path(path).read_text(encoding='utf-8-sig'))

def cached_parts(path, wanted):
    found, buffer, level = {}, [], 0
    with Path(path).open(encoding='utf-8-sig') as handle:
        for line in handle:
            if not buffer and line.strip() != 'UrlConfig':
                continue
            buffer.append(line)
            level += line.count('{')-line.count('}')
            if level == 0 and len(buffer) > 1:
                text = ''.join(buffer)
                if any(re.search(r'^\s*name = '+re.escape(name)+r'\s*$', text, re.M) for name in wanted):
                    url = parse(text).nodes[0]
                    for part in url.children('PART'):
                        if part.get('name') in wanted:
                            found[part.get('name')] = part
                buffer = []
    missing = set(wanted)-set(found)
    if missing:
        raise ValueError('Missing installed cache parts: '+str(missing))
    return found

if __name__ == '__main__':
    root = Path(__file__).resolve().parents[4]
    wanted = ['probeStackSmall','probeStackLarge','radialDecoupler1-2','Decoupler_2',
              'launchClamp1','sepMotor1','structuralPanel2','structuralIBeam2','fairingSize3']
    parts = cached_parts(root/'GameData/ModuleManager.ConfigCache', wanted)
    for name, part in parts.items():
        print(name, 'mass='+str(part.get('mass')), 'scale='+str(part.get('rescaleFactor')),
              [(k,v) for k,v in part.values if k.startswith('node_')])
    out = root/'BuildArtifacts/TantaresStudy-20261116/stock-cache.cfg'
    out.write_text(''.join(p.dump() for p in parts.values()), encoding='utf-8')
    extra = cached_parts(root/'GameData/ModuleManager.ConfigCache',
                         ['nflv-decoupler-radial-1','nflv-fueltank-5-4','kerbnraptest','KzProcFairingSide2'])
    (out.parent/'extra-cache.cfg').write_text(''.join(p.dump() for p in extra.values()),encoding='utf-8')
