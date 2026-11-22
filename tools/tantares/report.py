"""Write the implementation's mass ledger and reference throttle limitations."""
import json
from pathlib import Path
import build as b

def main():
    data=json.loads((b.OUT/'AO/Mods/TantaresLV/Design.json').read_text())
    calibration=json.loads((b.OUT/'CalibrationReport.json').read_text())
    validation=json.loads((b.OUT/'Validation.json').read_text())
    data['notes'][-1]=f"Original user-edited Energia is preserved; the calibrated example follows the selected {calibration['part_count']}-part connection tree and uses a 100 t test payload."
    core_burn=797*9.80665*454.5/(4*1961)
    booster_burn=340*9.80665*337.1/7904
    stages=dict(core=dict(diameter_m=7.75,height_m=58.765,dry_t=50,propellant_t=797,wet_t=847,
                         ignition_lead_s=7,post_liftoff_burn_s=470,
                         ideal_full_throttle_burn_s=core_burn,mean_throttle_for_reference=core_burn/477),
                booster=dict(diameter_m=3.92,height_m=39.46,dry_t=27.5,propellant_t=340,wet_t=367.5,
                            ignition_lead_s=3,post_liftoff_burn_s=156,
                            ideal_full_throttle_burn_s=booster_burn,mean_throttle_for_reference=booster_burn/159))
    data['stage_reference']=stages
    data['calibrated_user_example']=calibration
    (b.OUT/'AO/Mods/TantaresLV/Design.json').write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding='utf-8')
    lines=[
        'Tantares Energia parameter revision - 2026-11-17',
        '',
        'AUTHORITATIVE BASELINE: parameters supplied by the user, not the prior RO-derived stage budgets.',
        'Ts: 7.75 m x 58.765 m; 50 t dry + 797 t propellant = 847 t wet; 4 RD-0120.',
        'Block A: 3.92 m x 39.46 m; 27.5 t dry + 340 t propellant = 367.5 t wet; 1 RD-170.',
        'Ts + four Block A = 2317 t; with 100 t payload = 2417 t before external payload attachments.',
        '',
        'COMPLETE CORE DRY-MASS LEDGER (t)',
        'Main tank 27.704; engine mount 3; annular tank 2.5; nose and avionics 3; four engines 13.796; total 50.',
        'Core propellant allocations (t): main 590; mount 22; annular 40; nose 145; total 797.',
        'The complete nose includes 6000 EC, a 0.1 EC/s uncrewed command computer, SAS 4 and RemoteTech 64 Mm passive omni.',
        'The Energia-M end section receives the same avionics so control remains with the core after payload release.',
        'The fixed battery is declared as RF UNMANAGED_RESOURCE as well as a part resource; clearing liquid tank contents does not remove it.',
        '',
        'COMPLETE BOOSTER DRY-MASS LEDGER (t)',
        'Two long body sections plus one short: 13.1; slanted nose 1.25; RD-170 9.75;',
        'radial separator 0.4; forward recovery housing 1; aft housing 2; total 27.5.',
        'The pair of recovery equipment bays contributes 3 t per booster.',
        'Propellant: body 330 + nose 10 = 340 t. All capacities are fixed literal litres using AO Kerosene/LOX and Hydrogen/LOX ratios.',
        '',
        'SHARED-PART CONSEQUENCES',
        'Zenit keeps 320.91/80.9 t stage propellant and 27.99/8.5 t stage dry masses.',
        'The shared tank bodies have a B9 mass-only Stage structure switch. ZenitFirstStage adds 4.74 t over the lighter Energia body across its three first-stage tanks; RF fuel and volume are not switched by B9.',
        'Zenit upper stage remains 8.5 t dry excluding the separate PF base and panels.',
        'Energia-M keeps its 28 t dry / 244 t propellant core. Its two expendable boosters omit the 3 t pair of recovery housings each.',
        '',
        'FAIRINGS AND TWEAKSCALE',
        'rotanev_lv_fairing_s4_1: PF base, default 7.5 m, range 5-10 m.',
        'hydra_lv_saf_s2_1: PF base, default 3.92 m, range 2.5-5 m.',
        'PF normalized ring model, resize controller, shell attachment nodes, shielding and top payload decoupler replace the previous stock/SAF systems.',
        'PF bases own their sizing and have no TweakScale. All other 22 imported parts use stack, actual nominal default diameters and lists containing those diameters.',
        'PF base and panel masses are procedural; example mass reports exclude the runtime-generated shell mass.',
        '',
        'USER CRAFT',
        f"{calibration['file']}: retains all {calibration['part_count']} part IDs, parent-child links and booster azimuths. The test payload is set from the source's {calibration['source_test_payload_t']:g} t to the specified 100 t design reference; its shape and other modules are preserved.",
        f"Fuel 2157 t; loaded mass {calibration['loaded_launcher_mass_t']:.6f} t; external carrier and its separator add {calibration['external_carrier_and_separator_mass_t']:.6f} t.",
        f"Ground support mass {calibration['ground_support_mass_t']:.3f} t is separate; pad assembly mass {calibration['loaded_pad_assembly_mass_t']:.6f} t.",
        'The original AO - Energia.craft and all .crmgr files are preserved. Use the separately named calibrated file for these new parameters.',
        'Stack joints are re-snapped to new node positions; the duplicate runtime ring IDs are replaced by unique source ring_a/b/c/d connections.',
        '',
        'IGNITION AND BURN-TIME REFERENCE',
        'Core T-7, then 470 s after liftoff; boosters T-3, then 156 s after liftoff.',
        f'With unchanged engine vacuum thrust/ISP, ideal full-throttle depletion times are {core_burn:.3f} s / {booster_burn:.3f} s.',
        f'Matching 477 s / 159 s total burn therefore needs approximately {core_burn/477*100:.3f}% / {booster_burn/159*100:.3f}% mean throttle, including the ground ignition periods.',
        'These estimates neglect engine startup transients. An actual throttle profile and launch hold-down are needed; cfg changes do not implement an automatic countdown or timed cutoff.',
        '',
        'VALIDATION',
        f"{validation['checks']} offline checks; installed KSP ConfigNode parser also accepts the staged cfg/craft files.",
        'No KSP launch. Actual ModuleManager integration, PF editor visuals and flight performance remain unverified in game.',
    ]
    (b.OUT/'AO/Mods/TantaresLV/ParameterReport.txt').write_text('\n'.join(lines)+'\n',encoding='utf-8')
    published=[x for x in json.loads((b.OUT/'SampleReport.json').read_text()) if x['file']!='AO - Energia.craft']+[calibration]
    (b.OUT/'AO/Mods/TantaresLV/SampleReport.json').write_text(json.dumps(published,indent=2),encoding='utf-8')
    print('Wrote ParameterReport.txt and the complete stage reference into Design.json.')

if __name__=='__main__': main()
