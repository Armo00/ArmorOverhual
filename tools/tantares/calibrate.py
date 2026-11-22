"""Make a separate, calibrated Energia from an explicit user-selected template.

Preserve all part IDs, the connection tree, payload modules and booster azimuths.
Only AO parts receive new fuel/avionics/stack-scale snapshots. Re-snap their
changed attachment nodes and translate attached payloads as rigid subassemblies.
The source is read-only; publication is separate and refuses existing outputs.
"""
import argparse
import copy
import hashlib
import json
import math
from pathlib import Path
from cfg import read
import build as b
from samples import add,sub,rotate

def internal(p): return p.get('part').rsplit('_',1)[0].replace('.','_')
def xyz(p): return tuple(b.floats(p.get('pos')))
def quat(p):
    q=b.floats(p.get('rot')); norm=math.sqrt(sum(x*x for x in q))
    return tuple(x/norm for x in q)
def local(q,v): return rotate((-q[0],-q[1],-q[2],q[3]),v)
def replace_module(p,module):
    p.nodes=[n for n in p.nodes if not(n.name=='MODULE' and n.get('name')==module.get('name'))]
    p.nodes.append(copy.deepcopy(module))

def calibrate(source):
    before=source.read_bytes(); craft=read(source); old=copy.deepcopy(craft)
    parts=craft.children('PART'); lookup={p.get('part'):p for p in parts}
    originals={p.get('part'):p for p in old.children('PART')}
    parents={v:p.get('part') for p in parts for k,v in p.values if k=='link'}
    roots=[p for p in parts if p.get('part') not in parents]; assert len(roots)==1
    assert internal(roots[0])=='rotanev_lv_fuel_tank_s4_4'
    old_design=json.loads((b.ROOT/'BuildArtifacts/TantaresImplementation-20261116/AO/Mods/TantaresLV/Design.json').read_text())['parts']
    source_payload_mass=0
    assigned={uid:{} for uid in lookup}
    for p in parts:
        name=internal(p)
        if name=='kerbnraptest':
            weight=p.module('ModuleTestWeight'); source_payload_mass=float(weight.get('mass'))
            base_mass=source_payload_mass-float(p.get('modMass','0'))
            weight.set('mass',100).set('currentMass',100).set('deltaMass',b.fmt(100-base_mass))
            p.set('modMass',b.fmt(100-base_mass))
        if name not in b.PARTS: continue
        prefab=b.PARTS[name]
        ts=prefab.module('TweakScale')
        if ts:
            ts=copy.deepcopy(ts); default=ts.get('defaultScale')
            ts.set('currentScale',default).set('currentScaleFactor',1).set('isEnabled','True')
            replace_module(p,ts)
        tank=prefab.module('ModuleFuelTanks')
        if tank:
            tank=copy.deepcopy(tank); tank.set('mass',0).set('_numberOfAddedMLILayers',0).set('isEnabled','True')
            replace_module(p,tank)
            p.nodes=[n for n in p.nodes if n.name!='RESOURCE']
            for t in tank.children('TANK'):
                p.add('RESOURCE',name=t.get('name'),amount=t.get('amount'),maxAmount=t.get('maxAmount'),
                      flowState='True',isTweakable='True',hideFlow='False',flowMode='Both')
            p.set('modMass',0)
        if prefab.module('ModuleB9PartSwitch'):
            # The imported tank has just this mass-only B9 switch. Keep the
            # user's Energia at the lightweight Block A structure baseline.
            switch=prefab.module('ModuleB9PartSwitch')
            saved=p.module('ModuleB9PartSwitch')
            if saved is None: saved=p.add('MODULE',name='ModuleB9PartSwitch',moduleID='aoStageStructure')
            assert saved.get('moduleID')=='aoStageStructure'
            saved.set('currentSubtype','BlockA').set('isEnabled','True')
        for r in prefab.children('RESOURCE'): p.nodes.append(copy.deepcopy(r))
        if name in b.DESIGN and b.DESIGN[name].get('avionics'):
            for m in ('ModuleCommand','ModuleSAS','MechJebCore','ModuleSPU','ModuleRTAntennaPassive'):
                if prefab.module(m): replace_module(p,prefab.module(m))
    def node(p,key):
        prefab=b.PARTS[internal(p)]
        v=b.floats(prefab.get('node_stack_'+key)); s=float(prefab.get('rescaleFactor'))
        return tuple(x*s for x in v[:3]),tuple(v[3:6])
    def choose_key(p,other,used):
        prefab=b.PARTS[internal(p)]
        # Runtime plugins can collapse ring_a/b/c/d to duplicate 'ring' IDs in
        # craft metadata. Select the unique source node by the actual old joint.
        oldp=originals[p.get('part')]; oldother=originals[other.get('part')]
        oldlocal=local(quat(oldp),sub(xyz(oldother),xyz(oldp)))
        children=[(k.removeprefix('node_stack_'),b.floats(v)) for k,v in prefab.values if k.startswith('node_stack_') and k.removeprefix('node_stack_') not in used]
        target_y=oldlocal[1]
        if 'engine_mount_s4_4' in internal(p) and 'rd_0120' in internal(other):
            children=[(k,v) for k,v in children if k.startswith('ring_')]
            return min(children,key=lambda kv:(kv[1][0]-oldlocal[0])**2+(kv[1][2]-oldlocal[2])**2)[0]
        key='top' if target_y>0 else 'bottom'
        assert any(k==key for k,v in children),(internal(p),internal(other),key)
        return key
    def move(p):
        uid=p.get('part'); oldp=originals[uid]
        for childid in [v for k,v in p.values if k=='link']:
            child=lookup[childid]; oldchild=originals[childid]
            both=internal(p) in b.PARTS and internal(child) in b.PARTS
            if both and oldchild.get('attm')=='0':
                key=choose_key(p,child,assigned[uid]); childkey=choose_key(child,p,assigned[childid])
                pos=sub(add(xyz(p),rotate(quat(p),node(p,key)[0])),rotate(quat(child),node(child,childkey)[0]))
                assigned[uid][key]=childid; assigned[childid][childkey]=uid
            else:
                delta=local(quat(oldp),sub(xyz(oldchild),xyz(oldp)))
                if internal(p) in b.DESIGN:
                    new=b.DESIGN[internal(p)]; previous=old_design[internal(p)]
                    ratio=new['rescale']/previous['rescale']
                    delta=(delta[0]*ratio,delta[1]*ratio*new['axial_stretch']/previous['axial_stretch'],delta[2]*ratio)
                pos=add(xyz(p),rotate(quat(p),delta))
                if internal(child).startswith('hydra_lv_fuel_tank_') and internal(p) not in b.PARTS:
                    # Keep the radial separator fixed; move the larger booster
                    # centre outward by its surface-node radius increase.
                    diff=(0,0,3.92/2-3.9/2)
                    pos=sub(pos,rotate(quat(child),diff))
            child.set('pos',b.vec(pos)); move(child)
    move(roots[0])
    maxgap=0
    for uid,p in lookup.items():
        if internal(p) in b.PARTS:
            p.values=[(k,v) for k,v in p.values if k!='attN']
            for key,other in assigned[uid].items():
                position,direction=node(p,key); enc=lambda v:'|'.join(b.fmt(x) for x in v)
                p.values.append(('attN',key+','+other+'_'+enc(position)+'_'+enc(direction)+'_'+enc(position)+'_'+enc(direction)))
                reverse=next(k for k,v in assigned[other].items() if v==uid)
                gap=math.dist(add(xyz(p),rotate(quat(p),position)),add(xyz(lookup[other]),rotate(quat(lookup[other]),node(lookup[other],reverse)[0])))
                maxgap=max(maxgap,gap)
            # Retain the game's collider name and native comma-style surface
            # record, but replace the scaled node position/direction.
            if p.get('srfN'):
                fields=p.get('srfN').split(','); prefab=b.PARTS[internal(p)]
                values=b.floats(prefab.get('node_attach')); scale=float(prefab.get('rescaleFactor'))
                pos=tuple(x*scale for x in values[:3]); direction=tuple(values[3:6])
                enc=lambda v:'|'.join(b.fmt(x) for x in v)
                p.set('srfN',','.join(fields[:3])+','+enc(pos)+','+enc(direction)+','+enc(pos))
        p.set('attPos0',p.get('pos')); p.set('attPos','0,0,0')
    assert maxgap<1e-6,maxgap
    densities={'Kerosene':.00082,'LqdOxygen':.001141,'LqdHydrogen':.00007085}
    prop=sum(float(r.get('amount'))*densities[r.get('name')] for p in parts for r in p.children('RESOURCE') if r.get('name') in densities)
    assert abs(prop-2157)<1e-6,prop
    dry=0
    extra=read(b.REF/'extra-cache.cfg')
    others=dict(b.STOCK); others.update({p.get('name'):p for p in extra.children('PART')})
    ground_mass=0
    for p in parts:
        name=internal(p)
        if name in b.DESIGN:
            mode=p.module('ModuleEngineConfigs')
            dry+=b.DESIGN[name]['variants'][mode.get('configuration')]['mass_t'] if mode else b.DESIGN[name]['dry_mass_t']
        else:
            partmass=float(others[name].get('mass'))+float(p.get('modMass','0'))
            if name=='launchClamp1' or any(m.get('name') in ('LaunchClamp','ModuleRestockLaunchClamp') for m in others[name].children('MODULE')): ground_mass+=partmass
            else: dry+=partmass
    # All connections, payload size/100 t test weight, IDs and azimuths survive.
    assert [p.get('part') for p in parts]==[p.get('part') for p in old.children('PART')]
    for p in parts:
        assert [v for k,v in p.values if k=='link']==[v for k,v in originals[p.get('part')].values if k=='link']
        if internal(p) not in b.PARTS:
            if internal(p)=='kerbnraptest':
                untouched=lambda n:[m for m in n.nodes if not(m.name=='MODULE' and m.get('name')=='ModuleTestWeight')]
                assert untouched(p)==untouched(originals[p.get('part')])
            else: assert p.nodes==originals[p.get('part')].nodes
    craft.set('ship','AO - Energia - Calibrated')
    craft.set('description',f'Calibrated from the user {len(parts)}-part Energia layout. Ts 50/847 t; four Block A 27.5/367.5 t each; test payload set to the 100 t design reference. Propellant {prop:.3f} t; loaded flight vehicle {dry+prop:.3f} t including the existing external payload carrier; ground clamps {ground_mass:.3f} t excluded. Flight verification pending. Mission reference core T-7/470 s, boosters T-3/156 s; requires launch hold-down and throttle profile.')
    output=b.OUT/'Crafts/AO - Energia - Calibrated.craft'; output.write_text(craft.dump(),encoding='utf-8')
    assert source.read_bytes()==before,'Never modify the input template'
    return dict(file=output.name,part_count=len(parts),dry_mass_t=dry,main_propellant_t=prop,
                loaded_launcher_mass_t=dry+prop,payload_t=100,template_sha256=hashlib.sha256(before).hexdigest(),
                ground_support_mass_t=ground_mass,loaded_pad_assembly_mass_t=dry+prop+ground_mass,
                source_test_payload_t=source_payload_mass,calibrated_test_payload_t=100,
                tree_and_ids_preserved=True,max_stack_node_gap_m=maxgap,source_unchanged=True,
                external_carrier_and_separator_mass_t=dry-150-100)

if __name__=='__main__':
    ap=argparse.ArgumentParser(); ap.add_argument('template',type=Path); args=ap.parse_args()
    b.tanks(); b.engines(); b.structural(); b.remote_tech(); b.appearance(); b.effective_parts()
    report=calibrate(args.template)
    (b.OUT/'CalibrationReport.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    print(json.dumps(report,indent=2))
