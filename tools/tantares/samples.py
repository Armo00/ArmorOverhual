"""Generate new launcher examples from calibrated prefab/node data, not user craft.

Native craft metadata is based on the author's examples. No existing save file
is read or rewritten. Publish using --samples-dir only after offline validation.
"""
import copy
import argparse
import hashlib
import json
import math
from pathlib import Path
from cfg import Node, read
import build as b

def qmul(a,c):
    x,y,z,w=a; X,Y,Z,W=c
    return (w*X+x*W+y*Z-z*Y,w*Y-x*Z+y*W+z*X,w*Z+x*Y-y*X+z*W,w*W-x*X-y*Y-z*Z)

def rotate(q,v):
    return qmul(qmul(q,(*v,0)),(-q[0],-q[1],-q[2],q[3]))[:3]

def yaw(angle):
    a=math.radians(angle)/2
    return (0,math.sin(a),0,math.cos(a))

def add(a,c): return tuple(x+y for x,y in zip(a,c))
def sub(a,c): return tuple(x-y for x,y in zip(a,c))

class Part:
    def __init__(self,name,index,position=(0,0,0),rotation=(0,0,0,1),stage=-1,config=None):
        self.name=name; self.index=index
        self.uid=name.replace('_','.')+'_'+str(2100000000+index)
        self.prefab=copy.deepcopy(b.PARTS.get(name,b.STOCK.get(name)))
        assert self.prefab is not None,name
        self.position=position; self.rotation=rotation; self.stage=stage; self.config=config
        self.parent=None; self.children=[]; self.attachments={}; self.surface=None
        self.structure=None
        self.resources={}
        self.mass=float(self.prefab.get('mass','0'))
        if config:
            self.mass=b.DESIGN[name]['variants'][config]['mass_t']
        tank=self.prefab.module('ModuleFuelTanks')
        if tank:
            self.resources={n.get('name'):float(n.get('maxAmount')) for n in tank.children('TANK')}

    def node(self,key):
        values=b.floats(self.prefab.get('node_stack_'+key))
        scale=float(self.prefab.get('rescaleFactor','1'))
        pf=self.prefab.module('ProceduralFairingBase')
        if pf:
            diameter=float(pf.get('baseSize')); adjusted=diameter*.9
            if key.startswith('connect'):
                angle=0 if key=='connect01' else math.pi
                return (math.cos(angle)*diameter/2,.04*adjusted,math.sin(angle)*diameter/2),(0,1,0)
            scale=adjusted
        return tuple(v*scale for v in values[:3]),tuple(values[3:6])

    def world_node(self,key): return add(self.position,rotate(self.rotation,self.node(key)[0]))

    def craft(self):
        p=Node('PART')
        for k,v in dict(part=self.uid,partName='Part',persistentId=3100000000+self.index,
                        pos=b.vec(self.position),attPos='0,0,0',attPos0=b.vec(self.position),
                        rot=b.vec(self.rotation),attRot=b.vec(self.rotation),attRot0='0,0,0,1',
                        mir='1,1,1',symMethod='Radial',autostrutMode='Grandparent',rigidAttachment='False',
                        istg=self.stage,dstg=self.stage,sidx=-1,sqor=-1,sepI=-1,
                        attm=1 if self.surface else 0,sameVesselCollision='False',
                        modCost=0,modMass=0,modSize='0,0,0',resPri=0).items(): p.set(k,v)
        for child in self.children: p.values.append(('link',child.uid))
        for node,other in self.attachments.items():
            pos,direction=self.node(node)
            encode=lambda v:'|'.join(b.fmt(x) for x in v)
            p.values.append(('attN',node+','+other.uid+'_'+encode(pos)+'_'+encode(direction)+'_'+encode(pos)+'_'+encode(direction)))
        if self.surface:
            values=b.floats(self.prefab.get('node_attach','0,0,0,0,0,-1'))
            scale=float(self.prefab.get('rescaleFactor','1'))
            pos=[v*scale for v in values[:3]]; direction=values[3:6]
            encode=lambda v:'|'.join(b.fmt(x) for x in v)
            p.values.append(('srfN','srfAttach,'+self.parent.uid+'_'+encode(pos)+'_'+encode(direction)+'_'+encode(pos)+'_'+encode(direction)))
        tank=self.prefab.module('ModuleFuelTanks')
        if tank:
            m=copy.deepcopy(tank)
            m.set('isEnabled','True').set('utilization',100).set('mass',0).set('_numberOfAddedMLILayers',0)
            for t in m.children('TANK'): t.set('amount',b.fmt(self.resources[t.get('name')]))
            p.nodes.append(m)
        if self.config:
            m=p.add('MODULE',name='ModuleEngineConfigs',isEnabled='True',configuration=self.config,techLevel=-1,origTechLevel=-1)
        if self.name in b.DESIGN and self.prefab.module('TweakScale'):
            scale=self.prefab.module('TweakScale').get('defaultScale')
            p.add('MODULE',name='TweakScale',isEnabled='True',type='stack',defaultScale=scale,currentScale=scale)
        # RF owns liquid resources; do not carry stock LF/Oxidizer from examples.
        for resource,amount in self.resources.items():
            cap=next(float(x.get('maxAmount')) for x in tank.children('TANK') if x.get('name')==resource)
            p.add('RESOURCE',name=resource,amount=b.fmt(amount),maxAmount=b.fmt(cap),flowState='True',isTweakable='True',hideFlow='False',flowMode=3)
        for r in self.prefab.children('RESOURCE'): p.nodes.append(copy.deepcopy(r))
        for name in ('ProceduralFairingBase','KzNodeNumberTweaker','ProceduralFairingSide',
                     'ModuleCommand','ModuleSAS','ModuleSPU','ModuleRTAntennaPassive'):
            if self.prefab.module(name): p.nodes.append(copy.deepcopy(self.prefab.module(name)))
        if self.prefab.module('ModuleB9PartSwitch'):
            p.add('MODULE',name='ModuleB9PartSwitch',moduleID='aoStageStructure',
                  currentSubtype=self.structure or 'BlockA',isEnabled='True')
        return p

class Craft:
    def __init__(self,title): self.title=title; self.parts=[]; self.stages={}
    def new(self,name,position=(0,0,0),rotation=(0,0,0,1),stage=-1,config=None):
        p=Part(name,len(self.parts)+1,position,rotation,stage,config); self.parts.append(p); return p
    def attach(self,parent,parentnode,name,childnode='bottom',stage=-1,config=None):
        p=self.new(name,rotation=parent.rotation,stage=stage,config=config)
        p.position=sub(parent.world_node(parentnode),rotate(p.rotation,p.node(childnode)[0]))
        p.parent=parent; parent.children.append(p)
        parent.attachments[parentnode]=p; p.attachments[childnode]=parent
        return p
    def surface(self,parent,name,position,rotation=(0,0,0,1),stage=-1):
        p=self.new(name,position,rotation,stage); p.parent=parent; p.surface=True; parent.children.append(p); return p
    def fill(self,parts,target_t,pair):
        maximum=sum(float(p.prefab.module('ModuleFuelTanks').get('volume')) for p in parts)
        volume=target_t/(pair[0]*pair[2]+pair[1]*pair[3])
        fraction=volume/maximum
        assert fraction<=1+1e-9,(self.title,target_t,fraction)
        for p in parts:
            p.resources={k:v*fraction for k,v in p.resources.items()}
    def totals(self):
        density={'Kerosene':.00082,'LqdOxygen':.001141,'LqdHydrogen':.00007085}
        return sum(p.mass for p in self.parts),sum(sum(v*density[k] for k,v in p.resources.items()) for p in self.parts)
    def write(self):
        # Shift all parts uniformly so the lowest stack node is clear of the pad.
        bottom=min(p.world_node('bottom')[1] for p in self.parts if p.prefab.get('node_stack_bottom'))
        for p in self.parts: p.position=add(p.position,(0,1-bottom,0))
        root=Node('__root__')
        dry,prop=self.totals()
        procedural=any(p.prefab.module('ProceduralFairingBase') for p in self.parts)
        shell_note=' Procedural fairing skin mass is additional and calculated by KSP.' if procedural else ''
        description=f'AO real-size {self.title}. No payload installed. Engine mode and fuel loads are preset. Fixed dry {dry:.3f} t; main propellant {prop:.3f} t; loaded launcher {dry+prop:.3f} t.{shell_note} Launch lowest stage first. Flight verification pending.'
        for k,v in dict(ship=self.title,version='1.12.5',description=description,type='VAB',size='18,80,18',
                        steamPublishedFileId=0,persistentId=1800000000+len(self.parts),rot='0,0,0,1',
                        missionFlag='Squad/Flags/default',vesselType='Ship').items(): root.set(k,v)
        for p in self.parts: root.nodes.append(p.craft())
        output=b.OUT/'Crafts'/(self.title+'.craft'); output.parent.mkdir(parents=True,exist_ok=True)
        output.write_text(root.dump(),encoding='utf-8')
        # Validate actual connections, every native id and RF load before publication.
        rootparts=[p for p in self.parts if p.parent is None]; assert len(rootparts)==1
        for p in self.parts:
            for key,other in p.attachments.items():
                reciprocal=next(k for k,v in other.attachments.items() if v is p)
                gap=math.dist(p.world_node(key),other.world_node(reciprocal))
                assert gap<1e-7,(self.title,p.uid,key,gap)
        return dict(file=output.name,part_count=len(self.parts),dry_mass_t=dry,main_propellant_t=prop,
                    loaded_launcher_mass_t=dry+prop,payload_t=0,stack_node_gaps_below_m=1e-7,
                    procedural_fairing_skin_mass_additional=procedural,
                    engine_modes={p.uid:p.config for p in self.parts if p.config})

def zenit():
    c=Craft('AO - Zenit-2')
    tank=c.new('hydra_lv_fuel_tank_s2_3')
    mount=c.attach(tank,'bottom','hydra_lv_engine_mount_s2_2','top')
    c.attach(mount,'internal','tantares_lv_engine_rd_120_s0_1','top',stage=2,config='RD-120')
    for key in ('ring_a','ring_b','ring_c','ring_d'):
        c.attach(mount,key,'tantares_lv_engine_rd_8_s0_1','top',stage=2,config='RD-8-Chamber')
    probe=c.attach(tank,'top','probeStackSmall')
    # PF base stays with the launch vehicle and supplies its own top decoupler.
    fairing=c.attach(probe,'top','hydra_lv_saf_s2_1',stage=0)
    for key in ('connect01','connect02'):
        c.attach(fairing,key,'KzProcFairingSide2','connect',stage=1)
    interstage=c.attach(mount,'bottom','castor_truss_decoupler_s2_2','top',stage=2)
    short=c.attach(interstage,'bottom','hydra_lv_fuel_tank_s2_2','top')
    long1=c.attach(short,'bottom','hydra_lv_fuel_tank_s2_4','top')
    long2=c.attach(long1,'bottom','hydra_lv_fuel_tank_s2_4','top')
    c.attach(long2,'bottom','tantares_lv_engine_rd_170_s0_1','top',stage=3,config='RD-171')
    c.fill([short,long1,long2],320.91,b.KERO)
    for body in (short,long1,long2):
        body.structure='ZenitFirstStage'
        body.mass+=b.DESIGN[body.name]['zenit_first_stage_additional_dry_t']
    c.stages={'first':27.99,'second':8.5}
    return c

def energia(small=False):
    c=Craft('AO - Energia-M' if small else 'AO - Energia')
    main=c.new('rotanev_lv_fuel_tank_s4_3' if small else 'rotanev_lv_fuel_tank_s4_4')
    mount=c.attach(main,'bottom','rotanev_lv_engine_mount_s4_1' if small else 'rotanev_lv_engine_mount_s4_4','top')
    coretanks=[main,mount]
    if small:
        c.attach(mount,'bottom','tantares_lv_engine_rd_0120_s0_1','top',stage=2,config='RD-0120M')
        cap=c.attach(main,'top','rotanev_lv_cap_fuel_tank_s4_1'); coretanks.append(cap)
        fairing=c.attach(cap,'top','rotanev_lv_fairing_s4_1',stage=0)
        for key in ('connect01','connect02'):
            c.attach(fairing,key,'KzProcFairingSide2','connect',stage=1)
    else:
        for key in ('ring_a','ring_b','ring_c','ring_d'):
            c.attach(mount,key,'tantares_lv_engine_rd_0120_s0_1','top',stage=2,config='RD-0120')
        ring=c.attach(main,'top','rotanev_lv_toroidal_fuel_tank_s4_1'); coretanks.append(ring)
        nose=c.attach(ring,'top','rotanev_lv_nose_fuel_tank_s4_1'); coretanks.append(nose)
    for angle in ((0,180) if small else (15,165,210,330)):
        # Radius 6.4 m leaves 0.6 m between the 7.7 m core and 3.9 m booster.
        q=yaw(angle-90)
        radial=rotate(yaw(angle),(1,0,0))
        ctr=tuple(6.4*x for x in radial)
        attachpoint=add(ctr,rotate(q,(0,0,1.96)))
        dec=c.surface(main,'radialDecoupler1-2',attachpoint,yaw(angle),stage=1)
        short=c.surface(dec,'hydra_lv_fuel_tank_s2_2',ctr,q)
        high=c.attach(short,'top','hydra_lv_fuel_tank_s2_4')
        low=c.attach(short,'bottom','hydra_lv_fuel_tank_s2_4','top')
        cap=c.attach(high,'top','hydra_lv_nose_fuel_tank_s2_2')
        c.attach(low,'bottom','tantares_lv_engine_rd_170_s0_1','top',stage=2,config='RD-170')
        if not small:
            for name,y in (('hydra_lv_recovery_bay_srf_1',12),('hydra_lv_recovery_bay_srf_2',-8)):
                pos=add(ctr,tuple(1.96*x for x in radial)); pos=add(pos,(0,y,0))
                c.surface(short,name,pos,yaw(angle+90))
        c.fill([short,high,low,cap],340,b.KERO)
    c.fill(coretanks,244 if small else 797,b.HYDRO)
    return c

def build_samples():
    result=[craft.write() for craft in (zenit(),energia(),energia(True))]
    file=b.OUT/'SampleReport.json'; file.write_text(json.dumps(result,indent=2),encoding='utf-8')
    for item in result: print(item['file'],item['part_count'],'parts; loaded launcher',round(item['loaded_launcher_mass_t'],6),'t')
    return result

if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--samples-dir',type=Path,help='Publish NEW examples into this directory; refuse any existing same-name file.')
    args=parser.parse_args()
    b.tanks(); b.engines(); b.structural(); b.remote_tech(); b.appearance(); b.effective_parts()
    extras=b.REF/'extra-cache.cfg'
    b.STOCK.update({n.get('name'):n for n in read(extras).children('PART')})
    results=build_samples()
    if args.samples_dir:
        targets=[args.samples_dir/item['file'] for item in results]
        if any(p.exists() for p in targets):
            raise RuntimeError('Refusing to overwrite existing example craft files.')
        args.samples_dir.mkdir(parents=True,exist_ok=True)
        for target in targets:
            with target.open('xb') as handle:
                handle.write((b.OUT/'Crafts'/target.name).read_bytes())
