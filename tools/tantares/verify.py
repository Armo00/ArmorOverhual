"""Independent data/geometry/dependency audit of the staged adaptation and craft."""
import json
import math
import re
import hashlib
from pathlib import Path
from cfg import read
import build as b

checks=0
def require(test,message):
    global checks
    checks+=1
    if not test: raise AssertionError(message)

def close(x,y,tol=1e-6): return abs(x-y)<tol

def main():
    effective={n.get('name'):n for n in read(b.OUT/'effective-parts.cfg').nodes}
    design=json.loads((b.OUT/'AO/Mods/TantaresLV/Design.json').read_text())['parts']
    require(len(effective)==24,'Exactly 24 effective part ids')
    source_parts=[]
    for file in (b.OUT/'GameData').rglob('*.cfg'):
        source_parts.extend(p.get('name') for p in read(file).children('PART'))
    require(set(source_parts)==set(effective) and len(source_parts)==24,'Vendor cfg allowlist has no duplicate or unrelated PART')
    require(not any(x.startswith(('ao_tantares_','tantares_lv_engine_rd_0122')) for x in source_parts),'No cloned or RD-0122 part')
    for file in (b.OUT/'AO').rglob('*.cfg'):
        text=file.read_text(encoding='utf-8')
        require(text.startswith('// Modified 2026-11-17'),'Dated cfg header')
        for patch in read(file).nodes:
            if patch.name.startswith('@PART'):
                selector=patch.name.split('[',1)[1].split(']',1)[0]
                require(not any(x in selector for x in '*?'),'Explicit PART selector')
                require(':NEEDS[' in patch.name,'Guarded PART patch')
        if file.name=='FuelTank.cfg':
            require(not re.search(r'\$|\+=|\*=|/=',text),'No runtime capacity arithmetic')
    tankcount=0; enginecount=0
    for name,p in effective.items():
        require(p.get('title') and '#LOC_' not in p.get('title'),'Explicit title: '+name)
        require(p.get('tags') and 'tantares' in p.get('tags'),'Search tags: '+name)
        require(len(p.children('VABORGANIZER'))==1,'Exactly one VABO assignment: '+name)
        require(float(p.get('mass'))>0,'Positive explicit dry mass: '+name)
        pf=p.module('ProceduralFairingBase')
        if pf:
            require(p.module('TweakScale') is None,'PF owns sizing without a second controller: '+name)
            expected=(7.5,5,10) if name.startswith('rotanev') else (3.92,2.5,5)
            require(tuple(float(pf.get(k)) for k in ('baseSize','minSize','maxSize'))==expected,'PF default and allowed diameters')
            require(p.module('ModuleProceduralFairing') is None and p.module('ModuleSimpleAdjustableFairing') is None,'Old shell systems removed')
            require(p.module('KzNodeNumberTweaker') and p.module('KzFairingBaseShielding') and p.module('ModuleDecouple'),'PF node, shielding and payload release modules')
            require(not pf.children('UPGRADES'),'Tech upgrades cannot override the requested size limits')
            require(p.get('rescaleFactor')=='1','PF normalized prefab geometry')
        else:
            ts=p.module('TweakScale')
            require(ts is not None and ts.get('type')=='stack','Stack TweakScale adapter: '+name)
            diameter=design[name]['diameter_m'] or 3.92
            require(close(float(ts.get('defaultScale')),diameter),'Nominal diameter is the TweakScale default')
            require(any(close(float(x),diameter) for x in ts.get('scaleFactors').split(',')),'Nominal diameter appears among scale choices')
        assets=[]
        for m in p.children('MODEL'):
            file=b.OUT/'GameData'/(m.get('model')+'.mu')
            if not file.exists(): file=b.ROOT/'GameData'/(m.get('model')+'.mu')
            require(file.exists(),'MODEL dependency: '+str(file))
            assets.append(file.read_bytes())
        for m in p.children('MODULE'):
            for key in ('thrustVectorTransformName','gimbalTransformName'):
                if m.get(key): require(any(m.get(key).encode() in data for data in assets),'MU transform: '+name+' '+m.get(key))
        tank=p.module('ModuleFuelTanks')
        if re.fullmatch('hydra_lv_fuel_tank_s2_[1-4]',name):
            switch=p.module('ModuleB9PartSwitch')
            require(switch and switch.get('moduleID')=='aoStageStructure','Shared tank has a dedicated stage-structure mass switch')
            subtypes={s.get('name'):s for s in switch.children('SUBTYPE')}
            require(set(subtypes)=={'BlockA','ZenitFirstStage'} and subtypes['BlockA'].get('addedMass')=='0','Energia baseline remains unchanged')
            require(not any(s.get('tankType') or s.children('MODULE') for s in subtypes.values()),'B9 never switches fuel or engine modules')
        if tank:
            tankcount+=1
            require(len([m for m in p.children('MODULE') if m.get('name')=='ModuleFuelTanks'])==1,'Unique RF tank')
            require(all(r.get('name')=='ElectricCharge' for r in p.children('RESOURCE')),'No old fuel resources outside RF')
            require(tank.get('basemass')=='-1','Explicit dry mass cannot be overwritten by tank mass calculator')
            ts={t.get('name'):float(t.get('maxAmount')) for t in tank.children('TANK')}
            require(len(ts)==2 and 'LqdOxygen' in ts,'Exactly two intended tank resources')
            volume=float(tank.get('volume'))
            fuel='LqdHydrogen' if 'LqdHydrogen' in ts else 'Kerosene'
            require(close(sum(ts.values()),volume),'Capacity sum equals volume')
            require(close(ts[fuel]/volume,.7276 if fuel=='LqdHydrogen' else .37694087,1e-10),'AO tank fraction')
            # Liquid cylinder sections must have a physically possible envelope.
            if 'fuel_tank_s2_' in name and 'nose' not in name or name in ('rotanev_lv_fuel_tank_s4_3','rotanev_lv_fuel_tank_s4_4'):
                a=[float(x) for x in p.get('node_stack_top').split(',')]
                z=[float(x) for x in p.get('node_stack_bottom').split(',')]
                scale=float(p.get('rescaleFactor'))
                diameter=3.92 if name.startswith('hydra_') else 7.75
                envelope=math.pi*(diameter/2)**2*(a[1]-z[1])*scale*1000
                require(volume<envelope*.94,'Tank capacity leaves geometric allowance: '+name)
        mec=p.module('ModuleEngineConfigs')
        if mec:
            enginecount+=1
            require(p.module('ModuleEnginesRF') is not None,'Engine converted to ModuleEnginesRF')
            variants={c.get('name'):c for c in mec.children('CONFIG')}
            require(mec.get('configuration') in variants,'RF default CONFIG exists')
            for conf,c in variants.items():
                prop={n.get('name'):float(n.get('ratio')) for n in c.children('PROPELLANT')}
                f='LqdHydrogen' if 'LqdHydrogen' in prop else 'Kerosene'
                require(set(prop)=={f,'LqdOxygen'},'No Helium or missing resource in CONFIG')
                require(close(prop[f]/sum(prop.values()),.7276 if f=='LqdHydrogen' else .37694087,1e-10),'AO engine ratio')
                require(len(c.children('atmosphereCurve')[0].values)>=2,'Valid atmosphere curve')
                require(float(c.get('minThrust'))<=float(c.get('maxThrust')),'Throttle interval valid')
            wf=p.module('ModuleWaterfallFX')
            require(wf is not None and wf.get('engineID')=='MainNozzles','Waterfall RF engine binding')
            require(len([m for m in p.children('MODULE') if m.get('name')=='ModuleWaterfallFX'])==1,'No duplicate Waterfall module')
            require(wf.get('useRelativeScaling')=='false','Only one real-size scaling path')
            for t in wf.children('TEMPLATE'):
                token=t.get('templateName')
                require(any(token in f.read_text(encoding='utf-8-sig') for f in (b.ROOT/'GameData/Waterfall/Templates').glob('*.cfg')),'Installed Waterfall template '+token)
                require(any(t.get('overrideParentTransform').encode() in data for data in assets),'Waterfall parent MU transform')
            dre=p.module('ModuleAeroReentry')
            require(dre is not None and dre.get('leaveTemp')=='true','DRE leaves configured thermal ratings')
            require(close(float(dre.get('maxOperationalTemp')),float(p.get('maxTemp'))*.9),'DRE operational core temperature')
    require(tankcount==15 and enginecount==4,'Expected fuel tank and engine counts')
    require(not any(p.module('ModuleRCSFX') or p.module('ModuleRCS') for p in effective.values()),'No RCS invented for vernier engines')
    rd170=effective['tantares_lv_engine_rd_170_s0_1'].module('ModuleEngineConfigs')
    variants={c.get('name'):c for c in rd170.children('CONFIG')}
    require(set(variants)=={'RD-170','RD-171','RD-175'},'RD-170/171/175 share one part')
    require(rd170.get('configuration')=='RD-170','RD-170 remains the default')
    for conf,mass in (('RD-170',9.75),('RD-171',9.5),('RD-175',10.2)):
        require(close(float(rd170.get('origMass'))*float(variants[conf].get('massMult')),mass),'RF switched mass '+conf)
    require(variants['RD-170'].get('gimbalRangeXP')=='0' and variants['RD-171'].get('gimbalRangeXP')=='6','RF switches single vs dual plane')
    rd0120=effective['tantares_lv_engine_rd_0120_s0_1'].module('ModuleEngineConfigs')
    rd0120_variants={c.get('name'):c for c in rd0120.children('CONFIG')}
    require(set(rd0120_variants)=={'RD-0120','RD-0120M','RD-0120E'},'RD-0120/M/E share one part')
    require(rd0120.get('configuration')=='RD-0120','RD-0120 remains the default')
    rd0120e=rd0120_variants['RD-0120E']
    require(rd0120e.get('maxThrust')=='2400' and rd0120e.get('minThrust')=='1080','RD-0120E thrust and throttle range')
    require(all(config.get(key)=='10' for config in rd0120_variants.values()
                for key in ('gimbalRange','gimbalRangeXP','gimbalRangeXN','gimbalRangeYP','gimbalRangeYN')),
            'All RD-0120 configurations have 10-degree TVC')
    require(effective['tantares_lv_engine_rd_120_s0_1'].module('ModuleGimbal') is None,'Fixed RD-120 has no nonexistent gimbal transform')
    mass=lambda name:float(effective[name].get('mass'))
    core_names=['rotanev_lv_fuel_tank_s4_4','rotanev_lv_engine_mount_s4_4','rotanev_lv_toroidal_fuel_tank_s4_1','rotanev_lv_nose_fuel_tank_s4_1']
    booster_names=['hydra_lv_fuel_tank_s2_2','hydra_lv_fuel_tank_s2_4','hydra_lv_fuel_tank_s2_4','hydra_lv_nose_fuel_tank_s2_2','hydra_lv_recovery_bay_srf_1','hydra_lv_recovery_bay_srf_2']
    require(close(sum(mass(n) for n in core_names)+4*3.449,50),'Complete core is 50 t including engines and avionics')
    require(close(sum(mass(n) for n in booster_names)+9.75+.4,27.5),'Complete Block A is 27.5 t including separator and both housings')
    require(close(sum(design[n]['capacity_propellant_t'] for n in core_names),797),'Core carries exactly 797 t')
    require(close(sum(design[n]['capacity_propellant_t'] for n in booster_names if 'capacity_propellant_t' in design[n]),340),'Booster carries exactly 340 t')
    height=lambda n: (float(effective[n].get('node_stack_top').split(',')[1])-float(effective[n].get('node_stack_bottom').split(',')[1]))*float(effective[n].get('rescaleFactor'))
    require(close(sum(height(n) for n in core_names)+height('tantares_lv_engine_rd_0120_s0_1'),58.765),'Complete core height 58.765 m')
    require(close(sum(height(n) for n in booster_names if 'recovery_bay' not in n)+height('tantares_lv_engine_rd_170_s0_1'),39.46),'Complete booster height 39.46 m')
    for name in ('rotanev_lv_nose_fuel_tank_s4_1','rotanev_lv_cap_fuel_tank_s4_1'):
        p=effective[name]
        require(p.module('ModuleCommand').get('minimumCrew')=='0','Uncrewed core can control itself')
        require(p.module('ModuleSAS').get('SASServiceLevel')=='4','SAS 4')
        require(p.module('ModuleSPU') and p.module('ModuleRTAntennaPassive').get('OmniRange')=='64000000','Integrated RemoteTech core and antenna')
        require(any(r.get('name')=='ElectricCharge' and r.get('amount')=='6000' for r in p.children('RESOURCE')),'Integrated battery')
        require(any(r.get('name')=='ElectricCharge' and r.get('maxAmount')=='6000' for r in p.module('ModuleFuelTanks').children('UNMANAGED_RESOURCE')),'RF preserves the fixed battery independently of liquid tanks')
    samples=json.loads((b.OUT/'SampleReport.json').read_text())
    calibrated=json.loads((b.OUT/'CalibrationReport.json').read_text())
    expected_prop={'AO - Zenit-2.craft':401.81,'AO - Energia.craft':2157,'AO - Energia-M.craft':924,'AO - Energia - Calibrated.craft':2157}
    for file in (b.OUT/'Crafts').glob('*.craft'):
        craft=read(file); parts=craft.children('PART'); ids=[p.get('part') for p in parts]
        require(len(ids)==len(set(ids)),'Unique craft ids: '+file.name)
        if file.name=='AO - Energia - Calibrated.craft':
            require(len(parts)==calibrated['part_count'],'Calibration report and current source tree agree')
            require(close(calibrated['loaded_launcher_mass_t'],2417.99534883),'Calibrated flight mass includes 100 t payload and carrier')
            require(close(calibrated['ground_support_mass_t'],sum(10+float(p.get('modMass','0')) for p in parts if p.get('part').startswith('launchClamp1_'))),'Ground hardware is not counted as flight mass')
        for p in parts:
            for child in [v for k,v in p.values if k=='link']:
                require(child in ids,'No dangling craft child')
            for module in p.children('MODULE'):
                if module.get('name')=='ModuleEngineConfigs':
                    internal=p.get('part').rsplit('_',1)[0].replace('.','_')
                    require(module.get('configuration') in {c.get('name') for c in effective[internal].module('ModuleEngineConfigs').children('CONFIG')},'Saved RF mode exists')
            tank=next((m for m in p.children('MODULE') if m.get('name')=='ModuleFuelTanks'),None)
            if tank:
                require(sum(float(n.get('maxAmount')) for n in p.children('RESOURCE') if n.get('name')!='ElectricCharge')<=float(tank.get('volume'))+1e-6,'Saved liquid resources fit RF capacity')
                for t in tank.children('TANK'):
                    r=next(n for n in p.children('RESOURCE') if n.get('name')==t.get('name'))
                    require(close(float(t.get('amount')),float(r.get('amount'))),'Craft RF TANK/root resource consistency')
        densities={'Kerosene':.00082,'LqdHydrogen':.00007085,'LqdOxygen':.001141}
        prop=sum(float(r.get('amount'))*densities[r.get('name')] for p in parts for r in p.children('RESOURCE') if r.get('name') in densities)
        require(close(prop,expected_prop[file.name]),'Preserved stage propellant mass: '+file.name)
        require('Flight verification pending' in craft.get('description'),'Runtime validation limit is explicit')
        if file.name=='AO - Zenit-2.craft':
            bodies=[p for p in parts if p.module('ModuleB9PartSwitch') and p.module('ModuleB9PartSwitch').get('currentSubtype')=='ZenitFirstStage']
            require(len(bodies)==3,'Zenit first-stage structure selected on its three body tanks')
            extra=sum(design[p.get('part').rsplit('_',1)[0].replace('.','_')]['zenit_first_stage_additional_dry_t'] for p in bodies)
            require(close(extra,4.74),'Zenit retains its previous 27.99 t complete first-stage dry mass')
    manifest={str(p.relative_to(b.OUT/'GameData')):hashlib.sha256(p.read_bytes()).hexdigest() for p in (b.OUT/'GameData').rglob('*') if p.is_file()}
    result=dict(checks=checks,parts=24,engine_configs=6,samples=samples,asset_files=len(manifest),
                ksp_started=False,live_editor_and_flight_verified=False)
    (b.OUT/'Validation.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
    (b.OUT/'AssetManifest.json').write_text(json.dumps(manifest,indent=2),encoding='utf-8')
    print(f'PASS: {checks} dependency, mass, RF, plume, thermal, classification and craft checks.')

if __name__=='__main__': main()
