"""Offline Tantares adaptation builder. Writes only BuildArtifacts until --install.

Upstream binaries/models are local reference inputs, never vendored into the AO Git repo.
Sample craft publication is a separate, explicit operation; existing files are never replaced.
"""
import argparse
import copy
import hashlib
import json
import math
import shutil
from pathlib import Path
from cfg import Node, read

ROOT = Path(__file__).resolve().parents[4]
AO = ROOT/'GameData/zzzArmorOverhual'
REF = ROOT/'BuildArtifacts/TantaresStudy-20261116'
OUT = ROOT/'BuildArtifacts/TantaresImplementation-20261117'
HEADER = '// Modified 2026-11-17\n// Generated offline by tools/tantares/build.py. Capacities are literal litres.\n\n'
KERO = (.37694087, .62305913, .00082, .001141, 'Kerosene')
HYDRO = (.7276, .2724, .00007085, .001141, 'LqdHydrogen')
BOOSTER_SCALE = 3.92/2.5
CORE_SCALE = 7.75/5
# Full heights, including engine from its upper to lower attachment node.
BOOSTER_STRETCH = (39.46-3.75*BOOSTER_SCALE-2.5*1.52)/(18*BOOSTER_SCALE)
CORE_STRETCH = (58.765-(1.625+1.875+7.5)*CORE_SCALE-3*1.5625)/(24*CORE_SCALE)
INPUT = json.loads((REF/'selected-parts.json').read_text(encoding='utf-8'))
ORIGINAL = {name: read(REF/item['source']).nodes[0] for name,item in INPUT['parts'].items()}
STOCK = {n.get('name'): n for n in read(REF/'stock-cache.cfg').nodes}
PARTS, CONFIGS, DESIGN = {}, {}, {}

def fmt(value):
    return format(float(value), '.10f').rstrip('0').rstrip('.') or '0'

def vec(values):
    return ', '.join(fmt(v) for v in values)

def floats(value):
    return [float(v.strip()) for v in value.split(',')]

def patch(name, section):
    node = Node('@PART['+name+']:NEEDS[TantaresLV,RealFuels]:FINAL')
    CONFIGS.setdefault(section, []).append(node)
    return node

def remove(node, name):
    node.nodes.append(Node('!'+name+',*'))

def put(node, key, value):
    node.set('%'+key, value)

def add_module(node, name, **fields):
    result=node.add('MODULE', name=name)
    for k,v in fields.items():
        result.set(k, v)
    return result

def fixed_tank(node, mass, pair):
    f,o,rf,ro,fuel=pair
    volume=mass/(f*rf+o*ro)
    m=add_module(node,'ModuleFuelTanks', volume=fmt(volume), type='Default', basemass=-1, utilization=100)
    # basemass=-1 bypasses RF's automatic tank dry-mass calculation. The part
    # mass is an explicit allocation from the complete stage dry-mass ledger.
    for resource, fraction in ((fuel,f),('LqdOxygen',o)):
        amount=volume*fraction
        m.add('TANK',name=resource,amount=fmt(amount),maxAmount=fmt(amount))
    return volume

def base(name,title,mass,scale,category,tags,subcategory,diameter,section,stretch=1):
    n=patch(name,section)
    for k,v in dict(title=title,mass=fmt(mass),rescaleFactor=fmt(scale),category=category,
                    manufacturer='Tantares / Armor Overhaul', tags='tantares '+tags,
                    TechRequired='veryHeavyRocketry', cost=max(100,round(mass*2500)),
                    entryCost=max(1000,round(mass*12000)),crashTolerance=12,
                    breakingForce=1000,breakingTorque=1000,
                    bulkheadProfiles=('srf' if diameter==0 else 'ao_tantares_'+str(diameter).replace('.','p'))).items():
        put(n,k,v)
    put(n,'description',title+'. Real-size launch vehicle hardware. Match the engine configuration and propellant load to the Energia, Energia-M or Zenit stage being assembled.')
    put(n,'maxTemp',1200); put(n,'skinMaxTemp',1500)
    remove(n,'MODULE[TweakScale]')
    if subcategory!='fairings':
        ts=n.add('%MODULE[TweakScale]:NEEDS[TweakScale]')
        # Surface recovery housings use their parent stage's nominal diameter.
        default=diameter or 3.92
        put(ts,'name','TweakScale'); put(ts,'type','stack'); put(ts,'defaultScale',fmt(default))
        # Include 3.92 / 7.75 in this part's list without changing global stack.
        factors=sorted(set((.1,.3125,.625,.9375,1.25,1.5,1.875,2.25,2.5,3.35,3.75,3.92,4.25,5,5.4,6.25,7,7.5,7.75,10,20,default)))
        put(ts,'scaleFactors',vec(factors)); put(ts,'incrementSlide',vec([.01]*len(factors)))
    # Isotropic rescaleFactor already scales nodes. Only apply the EXTRA axial
    # stretch here, including every MODEL's local position and endcap transform.
    if stretch != 1:
        for i,model in enumerate(ORIGINAL[name].children('MODEL')):
            target=n.add('@MODEL,'+str(i))
            s=floats(model.get('scale','1,1,1')); s[1]*=stretch
            put(target,'scale',vec(s))
            p=floats(model.get('position','0,0,0')); p[1]*=stretch
            put(target,'position',vec(p))
        for k,v in ORIGINAL[name].values:
            if k.startswith('node_'):
                values=floats(v); values[1]*=stretch
                put(n,k,vec(values))
    DESIGN[name]=dict(title=title,dry_mass_t=mass,rescale=scale,axial_stretch=stretch,
                      diameter_m=diameter,subcategory=subcategory,source=INPUT['parts'][name]['source'])
    return n

def tanks():
    # Block A: 27.5 t complete dry incl. RD-170 9.75, radial separator 0.4,
    # nose 1.25, recovery housings 1+2, and body 13.1 t.
    # 330 t in the modular body + 10 t nose = 340 t propellant.
    for i,length in enumerate((1,2,4,8),1):
        name=f'hydra_lv_fuel_tank_s2_{i}'
        prop=330*length/18
        n=base(name,f'Zenit / Energia Block A Tank - {length*BOOSTER_SCALE*BOOSTER_STRETCH:.3f} m',
               13.1*length/18,BOOSTER_SCALE,'FuelTank','zenit energia energia-m block-a kerolox tank 3.92','realRockets',3.92,'FuelTank.cfg',BOOSTER_STRETCH)
        remove(n,'RESOURCE'); remove(n,'MODULE[ModuleFuelTanks]')
        DESIGN[name]['capacity_propellant_t']=prop
        DESIGN[name]['capacity_l']=fixed_tank(n,prop,KERO)
        # Keep the previously selected Zenit first-stage dry mass despite the
        # new, lighter Block A specification. This switch changes mass only;
        # RF keeps sole ownership of resources and capacity.
        switch=n.add('MODULE:NEEDS[B9PartSwitch]',name='ModuleB9PartSwitch',
                     moduleID='aoStageStructure',switcherDescription='Stage structure')
        switch.add('SUBTYPE',name='BlockA',title='Energia / upper-stage structure',addedMass=0)
        switch.add('SUBTYPE',name='ZenitFirstStage',title='Zenit first-stage structure',addedMass=fmt(4.74*length/18))
        DESIGN[name]['zenit_first_stage_additional_dry_t']=4.74*length/18
    # Zenit upper stage: 80.9 t propellant, 8.5 t complete dry mass.
    # The revised shared body contributes 73.333333 t capacity.
    extra=80.9-330*4/18
    name='hydra_lv_engine_mount_s2_2'
    mount_mass=8.5-(13.1*4/18)-1.125-.38-.1
    n=base(name,'Zenit Second-Stage Engine Mount',mount_mass,BOOSTER_SCALE,'Structural',
           'zenit second stage engine mount kerolox tank 3.92','engineMount',3.92,'FuelTank.cfg')
    remove(n,'RESOURCE'); remove(n,'MODULE[ModuleFuelTanks]')
    DESIGN[name]['capacity_propellant_t']=extra
    DESIGN[name]['capacity_l']=fixed_tank(n,extra,KERO)
    for i in (1,2):
        name=f'hydra_lv_nose_fuel_tank_s2_{i}'
        n=base(name,f'Energia Block A Nose Tank {"AB"[i-1]}',1.25,BOOSTER_SCALE,'FuelTank',
               'energia energia-m block-a nose kerolox tank 3.92','realRockets',3.92,'FuelTank.cfg')
        remove(n,'RESOURCE'); remove(n,'MODULE[ModuleFuelTanks]')
        DESIGN[name]['capacity_propellant_t']=10
        DESIGN[name]['capacity_l']=fixed_tank(n,10,KERO)
    # User baseline: Ts 50 t dry / 797 t propellant, including four engines
    # and integrated nose avionics. Capacities are component allocations, not
    # additional dry-mass reserves. Energia-M retains its 244/28 core target.
    core={
        'rotanev_lv_engine_mount_s4_1':('Energia-M Single-Engine Mount',2.0,15,1),
        'rotanev_lv_engine_mount_s4_4':('Energia Four-Engine Mount',3.0,22,1),
        'rotanev_lv_fuel_tank_s4_3':('Energia-M Core Tank Section',28-3.449-2-3,214,.805),
        'rotanev_lv_fuel_tank_s4_4':('Energia Core Tank Section',50-4*3.449-3-3-2.5,590,CORE_STRETCH),
        'rotanev_lv_nose_fuel_tank_s4_1':('Energia Core Nose Tank and Avionics',3,145,1),
        'rotanev_lv_toroidal_fuel_tank_s4_1':('Energia Core Annular Tank S',2.5,40,1),
        'rotanev_lv_toroidal_fuel_tank_s4_2':('Energia Core Annular Tank L',5,80,1),
        'rotanev_lv_cap_fuel_tank_s4_1':('Energia Core Tank End Section',3,15,1),
    }
    for name,(title,mass,prop,stretch) in core.items():
        mount='engine_mount' in name
        n=base(name,title,mass,CORE_SCALE,'Structural' if mount else 'FuelTank',
               'energia energia-m block-ts core hydrolox tank 7.75'+(' engine mount' if mount else ''),
               'engineMount' if mount else 'realRockets',7.75,'FuelTank.cfg',stretch)
        remove(n,'RESOURCE'); remove(n,'MODULE[ModuleFuelTanks]')
        DESIGN[name]['capacity_propellant_t']=prop
        DESIGN[name]['capacity_l']=fixed_tank(n,prop,HYDRO)
        if name in ('rotanev_lv_nose_fuel_tank_s4_1','rotanev_lv_cap_fuel_tank_s4_1'):
            avionics(n,name)

def avionics(n,name):
    # A command computer and battery, not a reaction wheel in a heavy launcher.
    put(n,'tags',n.get('%tags')+' avionics probe control sas rt2 remotetech battery')
    put(n,'description',n.get('%title')+'. Integrated uncrewed avionics, SAS level 4 and 6000 EC battery; command computer draws 0.1 EC/s. RemoteTech provides a 64 Mm passive omni. Avionics and battery mass are included in the explicit dry-mass allocation.')
    if name=='rotanev_lv_nose_fuel_tank_s4_1':
        put(n,'vesselType','Ship')
    remove(n,'MODULE[ModuleCommand]'); remove(n,'MODULE[ModuleSAS]')
    command=add_module(n,'ModuleCommand',minimumCrew=0)
    command.add('RESOURCE',name='ElectricCharge',rate=.1)
    add_module(n,'ModuleSAS',SASServiceLevel=4)
    mj=n.add('%MODULE[MechJebCore]:NEEDS[MechJeb2]'); put(mj,'name','MechJebCore')
    # RF supports fixed unmanaged batteries outside the resizable tank volume.
    # Declare the battery here as well so clearing/changing liquid tank contents
    # cannot remove the integrated command computer's power supply.
    n.module('ModuleFuelTanks').add('UNMANAGED_RESOURCE',name='ElectricCharge',amount=6000,maxAmount=6000)
    n.add('RESOURCE',name='ElectricCharge',amount=6000,maxAmount=6000)
    DESIGN[name]['avionics']=dict(electric_charge=6000,command_EC_per_s=.1,SAS_level=4,
                                  remote_tech_passive_omni_m=64000000)

def remote_tech():
    for name in ('rotanev_lv_nose_fuel_tank_s4_1','rotanev_lv_cap_fuel_tank_s4_1'):
        n=Node('@PART['+name+']:NEEDS[TantaresLV,RemoteTech]:FINAL')
        for item in ('MODULE[ModuleDataTransmitter]','MODULE[ModuleSPU]','MODULE[ModuleSPUPassive]',
                     'MODULE[ModuleRTAntenna]','MODULE[ModuleRTAntennaPassive]'):
            remove(n,item)
        add_module(n,'ModuleSPU',IsRTCommandStation='false')
        add_module(n,'ModuleRTAntennaPassive',OmniRange=64000000)
        CONFIGS.setdefault('RemoteTech',[]).append(n)

def engines():
    specs={
        'tantares_lv_engine_rd_170_s0_1':('RD-170 / RD-171 / RD-175 Kerolox Engine',9.5,1.52,3.92,'KeroloxEngines',
            [('RD-170',9.75,7904,3953,337.1,309.3,(0,0,6,6)),('RD-171',9.5,7904,3953,337.2,309.3,(6,6,6,6)),
             ('RD-175',10.2,9800,3500,340,310,(4,4,4,4))],KERO),
        'tantares_lv_engine_rd_0120_s0_1':('RD-0120 / RD-0120M / RD-0120E Hydrolox Engine',3.449,1.5625,2.5,'HydroloxEngines',
            [('RD-0120',3.449,1961,882.45,454.5,353.2,(10,10,10,10)),
             ('RD-0120M',3.449,1961.7,745.44,455.6,359.1,(10,10,10,10)),
             ('RD-0120E',3.449,2400,1080,454.5,353.2,(10,10,10,10))],HYDRO),
        'tantares_lv_engine_rd_120_s0_1':('RD-120 Zenit Upper-Stage Engine',1.125,1.576,2.0,'KeroloxEngines',
            [('RD-120',1.125,833.56,583.49,350,175,(0,0,0,0))],KERO),
        'tantares_lv_engine_rd_8_s0_1':('RD-8 Vernier Chamber - 1/4 Engine',.095,1.576,.625,'KeroloxEngines',
            [('RD-8-Chamber',.095,19.61,19.61,342,None,(0,0,33,33))],KERO),
    }
    for name,(title,mass,scale,diam,sub,variants,pair) in specs.items():
        restart_counts = {}
        if name in ('tantares_lv_engine_rd_120_s0_1', 'tantares_lv_engine_rd_8_s0_1'):
            base_name, *performance = variants[0]
            restart_counts = {f'{base_name}-{count}Start': count for count in (6, 10)}
            variants = variants + [(configuration, *performance) for configuration in restart_counts]
        n=base(name,title,mass,scale,'Engine','energia energia-m zenit rd170 rd-170 rd171 rd-171 rd175 rd-175' if '170' in name else
               ('energia energia-m rd0120 rd-0120 rd0120m rd-0120m rd0120e rd-0120e hydrolox' if '0120' in name else
                'zenit '+variants[0][0].lower()+' kerolox vernier' if 'rd_8_' in name else 'zenit rd120 rd-120 kerolox upper'),sub,diam,'Engines.cfg')
        if '0120' in name:
            put(n,'description',title+'. Real-size launch vehicle hardware. Match the engine configuration and propellant load to the Energia, Energia-M or Energia Enhanced core stage.')
        for item in ('RESOURCE','MODULE[ModuleEngineConfigs]','MODULE[ModuleAlternator]'):
            remove(n,item)
        put(n,'maxTemp',2100); put(n,'skinMaxTemp',2700)
        dre=n.add('%MODULE[ModuleAeroReentry]:NEEDS[DeadlyReentry]')
        for k,v in dict(name='ModuleAeroReentry',leaveTemp='true',maxOperationalTemp=1890,skinMaxOperationalTemp=2430).items():
            put(dre,k,v)
        engine=n.add('@MODULE[ModuleEngines*]'); put(engine,'name','ModuleEnginesRF')
        put(engine,'engineID','MainNozzles'); put(engine,'heatProduction',100)
        remove(engine,'PROPELLANT'); remove(engine,'atmosphereCurve')
        engine.add('PROPELLANT',name=pair[4],ratio=fmt(pair[0]),DrawGauge='True')
        engine.add('PROPELLANT',name='LqdOxygen',ratio=fmt(pair[1]))
        curve=engine.add('atmosphereCurve'); curve.values=[('key','0 '+fmt(variants[0][4])),('key','1 '+fmt(variants[0][5] or 1))]
        put(engine,'minThrust',fmt(variants[0][3])); put(engine,'maxThrust',fmt(variants[0][2]))
        if ORIGINAL[name].module('ModuleGimbal') is not None:
            g=n.add('%MODULE[ModuleGimbal]'); put(g,'gimbalTransformName','gimbalTransform')
            put(g,'gimbalRange',max(variants[0][6])); put(g,'useGimbalResponseSpeed','true'); put(g,'gimbalResponseSpeed',16)
            for key,value in zip(('gimbalRangeXP','gimbalRangeXN','gimbalRangeYP','gimbalRangeYN'),variants[0][6]): put(g,key,value)
        else:
            # RD-120 is a fixed engine and its MU has no gimbalTransform.
            # Do not fabricate a ModuleGimbal that would log missing transforms.
            remove(n,'MODULE[ModuleGimbal]')
        mec=add_module(n,'ModuleEngineConfigs',type='ModuleEnginesRF',engineID='MainNozzles',
                       configuration=variants[0][0],origMass=fmt(mass),modded='false',techLevel=-1,origTechLevel=-1)
        DESIGN[name]['variants']={}
        for conf,cmass,thrust,minthrust,isp,sl,gimbals in variants:
            settings=dict(name=conf,description=conf+' historical performance with AO standardized fuel ratios.',
                      maxThrust=fmt(thrust),minThrust=fmt(minthrust),heatProduction=100,massMult=fmt(cmass/mass),
                      ullage='True',pressureFed='False',ignitions=restart_counts.get(conf, 1),gimbalRange=max(gimbals))
            if conf=='RD-175':
                settings.update(description='Energia Enhanced game configuration based on the AO TD-175 Bronco Quad.',
                                heatProduction=98,ignitions=5,cost=5200)
            elif conf=='RD-0120E':
                settings.update(description='Uprated 2400 kN vacuum configuration for the Energia Enhanced core stage.')
            elif conf in restart_counts:
                settings.update(description=f'AO restartable {variants[0][0]} with {restart_counts[conf]} total ignitions.')
            c=mec.add('CONFIG',**settings)
            for key,value in zip(('gimbalRangeXP','gimbalRangeXN','gimbalRangeYP','gimbalRangeYN'),gimbals): c.set(key,value)
            c.add('PROPELLANT',name=pair[4],ratio=fmt(pair[0]),DrawGauge='True')
            c.add('PROPELLANT',name='LqdOxygen',ratio=fmt(pair[1]))
            c.add('IGNITOR_RESOURCE',name='ElectricCharge',amount=7 if conf=='RD-175' else 1)
            curve=c.add('atmosphereCurve'); curve.values=[('key','0 '+fmt(isp)),('key',('1 '+fmt(sl)) if sl is not None else '.448 1')]
            DESIGN[name]['variants'][conf]=dict(mass_t=cmass,thrust_vac_kN=thrust,min_thrust_vac_kN=minthrust,isp_vac_s=isp,gimbal_axes=gimbals)
        if name=='tantares_lv_engine_rd_170_s0_1':
            # The stock variant controls visibility. Widen only the shroud
            # in Unity X and Z so the original axial geometry stays in place.
            radial_scale=BOOSTER_SCALE/scale
            shroud_fit=n.add('MODULE:NEEDS[B9PartSwitch]',name='ModuleB9PartSwitch',
                             moduleID='aoRD170ShroudFit',affectDragCubes='true',affectFARVoxels='true')
            shroud_fit.add('SUBTYPE',name='BlockA').add('TRANSFORM',name='shroud_s2',scaleOffset=vec((radial_scale,1,radial_scale)))

def structural():
    recovery_prices = {
        'hydra_lv_recovery_bay_srf_1': (375, 1800),
        'hydra_lv_recovery_bay_srf_2': (875, 4200),
    }
    for name,title,mass,scale,sub,diam,tags in (
        ('hydra_lv_recovery_bay_srf_1','Energia Block A Recovery Equipment Bay A',1,BOOSTER_SCALE,'serviceBays',0,'energia block-a recovery bay forward'),
        ('hydra_lv_recovery_bay_srf_2','Energia Block A Recovery Equipment Bay B',2,BOOSTER_SCALE,'serviceBays',0,'energia block-a recovery bay aft'),
        ('castor_truss_decoupler_s2_2','Zenit Interstage Truss Decoupler',.65,BOOSTER_SCALE,'decouplers',3.92,'zenit interstage truss decoupler 3.92'),
        ('rotanev_lv_fairing_s4_1','Energia / Energia-M PF Fairing Base',2.5059375,1,'fairings',7.5,'energia energia-m payload procedural fairings pf base 7.5'),
        ('hydra_lv_saf_s2_1','Zenit PF Fairing Base',.460075443712,1,'fairings',3.92,'zenit payload procedural fairings pf base 3.92'),
    ):
        section='Fairings.cfg' if sub=='fairings' else 'Structural.cfg'
        if sub=='fairings': mass=.006*(diam*.9)**3+.013*(diam*.9)**2+.010*(diam*.9)
        n=base(name,title,mass,scale,'Payload' if sub in ('fairings','serviceBays') else 'Coupling',tags,sub,diam,section)
        if sub=='fairings':
            owner='TantaresSAF' if name=='hydra_lv_saf_s2_1' else 'TantaresLV'
            n.name='@PART['+name+']:NEEDS['+owner+',ProceduralFairings]:FINAL'
            fairing_base(n,diam,5 if diam==7.5 else 2.5,10 if diam==7.5 else 5)
        if name in recovery_prices:
            for key, value in zip(('cost','entryCost'),recovery_prices[name]): put(n,key,value)
            put(n,'description',title+'. Structural compartment for the Block A recovery equipment.')
        if sub=='decouplers':
            m=n.add('@MODULE[ModuleDecouple]'); put(m,'ejectionForce',700)

def fairing_base(n,diam,minimum,maximum):
    # PF scales its normalized one-metre model and nodes itself. Do not use
    # rescaleFactor=7.5 or stack TweakScale on top of its procedural controller.
    for key,_ in ORIGINAL[n.name.split('[',1)[1].split(']',1)[0]].values:
        if key.startswith('node_'): n.set('!'+key,'DELETE')
    for item in ('MODEL','MODULE[ModuleProceduralFairing]','MODULE[ModuleSimpleAdjustableFairing]',
                 'MODULE[ModuleJettison]','MODULE[ModulePartVariants]','MODULE[ModuleCargoBay]',
                 'MODULE[ModuleDecouple]','MODULE[ModuleToggleCrossfeed]',
                 'MODULE[ProceduralFairingBase]','MODULE[KzNodeNumberTweaker]',
                 'MODULE[KzFairingBaseShielding]','MODULE[TweakScale]','DRAG_CUBE'):
        remove(n,item)
    n.add('MODEL',model='ProceduralFairings/Assets/base_ring',scale='1, 0.4, 1')
    for key,value in dict(scale=1,rescaleFactor=1,attachRules='1,0,1,1,0',
                          stackSymmetry=1,tweakscale_ignore='true',fuelCrossFeed='False',
                          node_stack_top='0, 0.08, 0, 0, 1, 0, 6',
                          node_stack_bottom='0, 0, 0, 0, -1, 0, 6').items(): put(n,key,value)
    for i in range(1,9): put(n,'node_stack_connect'+f'{i:02}','0.5, 0.04, 0, 0, 1, 0, 0')
    put(n,'description',f'Procedural Fairings payload base. Default {diam} m; adjustable {minimum}-{maximum} m. Attach separate PF side panels to the connect nodes. The top-node payload decoupler is built in; PF controls diameter and mass.')
    add_module(n,'ProceduralFairingBase',mode='Payload',baseSize=diam,minSize=minimum,maxSize=maximum,
               diameterStepLarge=.5,diameterStepSmall=.05,sideThickness=.05,
               specificMass='0.006, 0.013, 0.010, 0',costPerTonne=1000,
               specificBreakingForce=1280,specificBreakingTorque=1280,
               decouplerEnabled='true',autoDecoupleTopNode='False',autoStrutSides='true')
    add_module(n,'KzNodeNumberTweaker',numNodes=2,nodePrefix='connect',maxNumber=8,
               radius=.5,shouldResizeNodes='False')
    add_module(n,'KzFairingBaseShielding')
    add_module(n,'ModuleDecouple',explosiveNodeID='top',ejectionForce=250,
               stagingEnabled='True',isOmniDecoupler='False')
    add_module(n,'ModuleToggleCrossfeed',crossfeedStatus='False',toggleEditor='True',toggleFlight='True')

def appearance():
    configs=[]
    for name in DESIGN:
        n=Node('@PART['+name+']:NEEDS[VABOrganizer]:FINAL')
        n.add('%VABORGANIZER').set('%organizerSubcategory',DESIGN[name]['subcategory'])
        configs.append(n)
    for d in sorted({x['diameter_m'] for x in DESIGN.values()}-{0}):
        n=Node('ORGANIZERBULKHEAD:NEEDS[VABOrganizer]')
        n.set('name','ao_tantares_'+str(d).replace('.','p')).set('Size',fmt(d)).set('Label',fmt(d)+' m').set('Color','0.65, 0.7, 0.25')
        configs.append(n)
    CONFIGS['VABO']=configs
    effects=[]
    for name in [x for x in DESIGN if 'variants' in DESIGN[x]]:
        folder=(REF/INPUT['parts'][name]['source']).parent
        upstream=read(folder/'_waterfall.cfg').nodes[0]
        n=Node('@PART['+name+']:NEEDS[TantaresLV,Waterfall]:FINAL')
        remove(n,'MODULE[ModuleWaterfallFX]')
        fx=copy.deepcopy(next(m for m in upstream.nodes if m.name=='MODULE' and m.get('name')=='ModuleWaterfallFX'))
        fx.set('useRelativeScaling','false')
        for template in fx.children('TEMPLATE'):
            scale=[value*DESIGN[name]['rescale'] for value in floats(template.get('scale','1,1,1'))]
            if template.get('templateName')=='waterfall-kerolox-lower-RD170-1' and name=='tantares_lv_engine_rd_170_s0_1':
                scale[2]=5
            elif template.get('templateName')=='waterfall-hydrolox-lower-4' and name=='tantares_lv_engine_rd_0120_s0_1':
                scale[2]*=2
            template.set('scale',vec(scale))
        n.nodes.append(fx)
        effects.append(n)
    CONFIGS['Waterfall']=effects

def effective_parts():
    # Small deterministic evaluator for generated explicit patches only. This
    # provides craft geometry and validation, not a replacement for ModuleManager.
    def apply(target,patch):
        for k,v in patch.values:
            if k.startswith('!'): target.values=[(a,b) for a,b in target.values if a!=k[1:]]
            else: target.set(k.lstrip('%@'),v)
        for child in patch.nodes:
            kind=child.name
            if kind.startswith('!'):
                selector=kind[1:].split(',')[0]
                if '[' in selector:
                    typ,patt=selector.split('[',1); patt=patt.rstrip(']')
                    target.nodes=[x for x in target.nodes if not(x.name==typ and (patt=='ModuleEngines*' and x.get('name','').startswith('ModuleEngines') or x.get('name')==patt))]
                else: target.nodes=[x for x in target.nodes if x.name!=selector]
            elif kind.startswith('@MODEL,'):
                apply(target.children('MODEL')[int(kind.split(',')[1])],child)
            elif kind.startswith(('@MODULE[','%MODULE[')):
                mod=kind.split('[',1)[1].split(']',1)[0]
                found=next((x for x in target.children('MODULE') if x.get('name')==mod or (mod=='ModuleEngines*' and x.get('name','').startswith('ModuleEngines'))),None)
                if found is None:
                    found=target.add('MODULE',name=mod)
                apply(found,child)
            elif kind.startswith('%'):
                typ=kind[1:]
                found=next(iter(target.children(typ)),None)
                if found is None: found=target.add(typ)
                apply(found,child)
            else:
                copied=copy.deepcopy(child)
                if ':NEEDS[' in copied.name: copied.name=copied.name.split(':NEEDS[',1)[0]
                target.nodes.append(copied)
    for name in DESIGN:
        PARTS[name]=copy.deepcopy(ORIGINAL[name])
        for section in ('FuelTank.cfg','Engines.cfg','Structural.cfg','Fairings.cfg','RemoteTech','Waterfall','VABO'):
            for n in CONFIGS.get(section,[]):
                if n.name.startswith('@PART['+name+']'): apply(PARTS[name],n)

def stage_sources():
    # The model source tree is pruned by exact cfg allowlist. Shared asset
    # directories carry no other part cfg, so no unrelated launchers can load.
    dest=OUT/'GameData'
    copied=set()
    def copy_file(source,relative):
        target=dest/relative
        if str(relative) in copied: return
        target.parent.mkdir(parents=True,exist_ok=True)
        shutil.copy2(source,target); copied.add(str(relative))
    for name,item in INPUT['parts'].items():
        source=REF/item['source']; game=source.parents
        owner='TantaresSAF' if name=='hydra_lv_saf_s2_1' else 'TantaresLV'
        base=REF/('TantaresSAF-v3.0' if owner=='TantaresSAF' else 'TantaresLV-v16.2')/'GameData'
        copy_file(source,source.relative_to(base))
        # Asset files in model directories may include implicitly referenced DDS
        # textures not named in cfg. Preserve all non-cfg assets in those dirs.
        directories={source.parent}
        for model in item['models']:
            directories.add((REF/model).parent)
        if owner=='TantaresLV' and 'variants' in DESIGN[name]:
            copy_file(source.parent/'_waterfall.cfg',(source.parent/'_waterfall.cfg').relative_to(base))
        for directory in directories:
            for file in directory.iterdir():
                if file.is_file() and file.suffix.lower() in ('.mu','.dds','.png','.tga','.mbm','.ogg','.wav'):
                    copy_file(file,file.relative_to(base))
    for mod,version,folders in (
        ('TantaresLV','TantaresLV-v16.2',('localisation','sounds','flags','resources','parts/FAIRINGS')),
        ('TantaresSAF','TantaresSAF-v3.0',('localisation',)),
    ):
        base=REF/version/'GameData'
        for folder in folders:
            for source in (base/mod/folder).rglob('*'):
                if source.is_file() and (folder!='parts/FAIRINGS' or source.suffix.lower()!='.cfg'):
                    copy_file(source,source.relative_to(base))
        for source in (REF/version).glob('*.version'):
            copy_file(source,Path(mod)/source.name)
    # Fallback stock particle models referenced by the original PART EFFECTS.
    fxroot=REF/'TantaresLV-v16.2/GameData/TantaresLV/fx'
    for name in ('tantares_lv_engine_rd_0120_s0_1_fx','tantares_lv_engine_rd_170_s0_1_fx',
                 'tantares_lv_engine_rd_120_s0_1_fx','tantares_lv_engine_rd_8_s0_1_fx'):
        p=fxroot/(name+'.mu')
        if p.exists(): copy_file(p,Path('TantaresLV/fx')/p.name)
    for p in fxroot.iterdir():
        if p.is_file() and p.suffix.lower() in ('.dds','.png','.tga','.mbm'):
            copy_file(p,Path('TantaresLV/fx')/p.name)
    return dest

def write_configs():
    for section,nodes in CONFIGS.items():
        rel=Path('Mods/TantaresLV')/section
        if section=='VABO': rel=Path('Mods/VABO/TantaresLV.cfg')
        if section=='Waterfall': rel=Path('Mods/Waterfall/TantaresLV/Engines.cfg')
        if section=='RemoteTech': rel=Path('Mods/RemoteTech/TantaresLVRT.cfg')
        file=OUT/'AO'/rel; file.parent.mkdir(parents=True,exist_ok=True)
        file.write_text(HEADER+''.join(n.dump()+'\n' for n in nodes),encoding='utf-8')
    data=OUT/'AO/Mods/TantaresLV/Design.json'
    data.write_text(json.dumps(dict(parts=DESIGN,
        sources=dict(tantareslv='6c965326bb85034eb84442743940815a5e8390a6',ro='dc3cb2435398925ddd228edd948c2fff04fcfa8c',
          energia_core='https://www.buran.ru/htm/2stage.htm',energia_m='https://www.buran.ru/htm/bigbook5.htm',
          zenit='RO_RN_Zenit_Tanks.cfg'),
        notes=['AO volume ratios; capacities calculated offline, no tank arithmetic in cfg.',
               'User-authoritative Energia Ts: diameter 7.75 m, height 58.765 m, dry 50 t, propellant 797 t, wet 847 t. Four RD-0120 included.',
               'Block A: diameter 3.92 m, height 39.46 m, dry 27.5 t including 0.4 t separator and 3 t of recovery housings, propellant 340 t, wet 367.5 t.',
               'Energia-M conceptual core baseline 244 t propellant / 28 t dry; unflown design, sources differ.',
               'Zenit keeps 320.91 / 80.9 t propellant and 27.99 / 8.5 t stage dry mass. B9 mass-only ZenitFirstStage body subtypes preserve the heavier Zenit structure; no B9 resource switching.',
               'RD-8 single chamber carries one quarter of full engine thrust and mass.',
               'No RCS module exists in the 24-part allowlist; RD-8 remains an engine.',
               'Recovery equipment bays have 1 t forward and 2 t aft dry mass.',
               'Core nose and M cap include 6000 EC, 0.1 EC/s computer, SAS 4 and RemoteTech 64 Mm passive omni.',
               'Energia + 4 Block A = 2317 t wet; adding 100 t payload gives 2417 t before any external payload carrier.',
               'PF bases use their own diameter controller and no TweakScale; all other imported parts use stack with nominal actual diameter.',
               'Mission reference: core ignition T-7 s, 470 s after liftoff; booster ignition T-3 s, 156 s after liftoff. Burn duration requires a throttle profile, not an artificial change to engine ISP.',
               'Original user-edited Energia is preserved; a separately named calibrated craft follows its selected connection tree and uses a 100 t test payload.']),ensure_ascii=False,indent=2),encoding='utf-8')

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--install',action='store_true'); args=ap.parse_args()
    OUT.mkdir(parents=True,exist_ok=True)
    tanks(); engines(); structural(); remote_tech(); appearance(); effective_parts()
    assert set(DESIGN)==set(ORIGINAL) and len(DESIGN)==24
    write_configs(); stage_sources()
    (OUT/'effective-parts.cfg').write_text(''.join(n.dump() for n in PARTS.values()),encoding='utf-8')
    count_configs = sum(len(part.get('variants', {})) for part in DESIGN.values())
    print(f'Built 24 parts, {count_configs} RF configurations, 4 real-size Waterfall modules; staged outside GameData.')
    if args.install:
        for mod in ('TantaresLV','TantaresSAF'):
            target=ROOT/'GameData'/mod
            if target.exists(): raise RuntimeError('Refusing to overwrite an existing mod directory: '+str(target))
        for mod in ('TantaresLV','TantaresSAF'):
            shutil.copytree(OUT/'GameData'/mod,ROOT/'GameData'/mod)
        for file in (OUT/'AO').rglob('*'):
            if file.is_file():
                target=AO/file.relative_to(OUT/'AO'); target.parent.mkdir(parents=True,exist_ok=True); shutil.copy2(file,target)
        print('Installed exact allowlist and AO-owned patches.')

if __name__=='__main__': main()
