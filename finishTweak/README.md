# Surface finish tweaks

Install this folder as part of Armor Overhual, with ModuleManager and B9 Part Switch. Each patch also requires its target mod. KIU supplies the shared zero-valued specular map used by its mapped materials.

New parts start in **Matte Finish**. **Default Finish** restores the model's finish. The original legacy module IDs and subtype names are kept so existing craft can retain their saved selections. Use the matching KIU revision that removes the old bundled finish patches.

- **KCLV** preserves the existing switch targets and includes the CZ-10B procedural fairing.
- **KCDE** covers Chang'e 2, Tianwen-1, Zhurong and Xuntian. Mixed models use selected renderers to preserve exposed optics and photovoltaic surfaces.
- **KCHS** covers the existing Mengzhou parts plus station hardware, Lanyue and specular parts on Shenzhou and Tiangong. Already-diffuse parts such as the current Tianzhou shells do not get an empty switch.
- **Hephaistos** covers Vulcan/ACES hardware, the GEM 63XL case, BE-4 housing and parafoil container. It leaves the RL10 and the fabric, nozzle and effect renderers out.

Finish patches do not replace diffuse, normal or emissive maps. Model-local scopes are specified by renderer transform names.
