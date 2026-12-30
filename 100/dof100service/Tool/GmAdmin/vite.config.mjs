import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import tailwind from '@tailwindcss/vite';
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync, existsSync, mkdirSync, symlinkSync } from 'node:fs';
import { resolve } from 'node:path';

const root = resolve('../../Work/vben-official');
const revision = 'eb059dbf0380df97d21d1975994949d91417fb70';
const head = execFileSync('git', ['-C',root,'rev-parse','HEAD'], {encoding:'utf8'}).trim();
if (head !== revision) throw new Error('Vben 源码版本不符，参见 README.md');
const core = root + '/packages/@core/';
const web = resolve('../../Server/GmWeb');
const deps = JSON.parse(readFileSync('package.json','utf8')).devDependencies;
// Vue SFC resolves type-only imports from the official sources, outside the build root.
function link(name,target) {
  const dir=resolve(root,'node_modules',name);
  if (existsSync(dir)) return;
  mkdirSync(resolve(dir,'..'),{recursive:true});
  symlinkSync(target,dir,'junction');
}
for (const name of Object.keys(deps)) link(name,resolve('node_modules',name));
link('@vben/tsconfig',resolve(root,'internal/tsconfig'));
const dashboard=resolve(root,'packages/effects/common-ui/src/ui/dashboard');
const aliases = { '@gm/page':resolve(root,'packages/effects/common-ui/src/components/page/page.vue'), '@gm/dashboard':dashboard, '@vben-core/design/src':resolve(core,'base/design/src'), '@vben/tailwind-config/theme': resolve('theme.generated.css') };
for (const dir of ['base/icons','base/shared','base/typings','base/design','composables',
                   'ui-kit/layout-ui','ui-kit/menu-ui','ui-kit/tabs-ui','ui-kit/shadcn-ui']) {
  const pkg = JSON.parse(readFileSync(core + dir + '/package.json','utf8'));
  link(pkg.name,resolve(core,dir));
  for (const [key,entry] of Object.entries(pkg.exports)) {
    const source = entry.production || entry.development || entry.types;
    if (source) aliases[pkg.name + key.slice(1)] = resolve(core,dir,source);
  }
}
// 沿用官方主题，只扫描 GM 实际引入的组件，不生成演示站的图表、文档、图标集。
const theme = readFileSync(root + '/internal/tailwind-config/src/theme.css','utf8')
  .replace("@import 'tailwindcss';", "@import 'tailwindcss' source(none);")
  .replace(/^@(plugin|source) .*$/gm,'');
writeFileSync('theme.generated.css', theme + [
  'layout-ui', 'menu-ui', 'tabs-ui', 'shadcn-ui/src/components', 'shadcn-ui/src/ui/button',
  'shadcn-ui/src/ui/breadcrumb','shadcn-ui/src/ui/input','shadcn-ui/src/ui/avatar','shadcn-ui/src/ui/badge','shadcn-ui/src/ui/progress','shadcn-ui/src/ui/card','shadcn-ui/src/ui/context-menu','shadcn-ui/src/ui/scroll-area','shadcn-ui/src/ui/tooltip',
  ...['tabs','label','separator','checkbox','switch','toggle','toggle-group','dialog','alert-dialog','sheet','pagination','popover','select'].map(name=>'shadcn-ui/src/ui/'+name),
  'shadcn-ui/src/ui/hover-card','shadcn-ui/src/ui/dropdown-menu'
].map(dir=>'\n@source "../../Work/vben-official/packages/@core/ui-kit/'+dir+'";').join('') + '\n@source "./*.vue";\n@source "./controls.js";\n@source "../../Work/vben-official/packages/effects/common-ui/src/components/page";\n@source "../../Work/vben-official/packages/effects/common-ui/src/ui/dashboard/workbench";\n');
const ep=JSON.parse(readFileSync('node_modules/@iconify-json/ep/icons.json','utf8'));
const localIcons=Object.fromEntries(['expand','fold'].map(name=>[name,{...ep.icons[name],width:ep.width,height:ep.height}]));
export default defineConfig({
  define:{'process.env.NODE_ENV':JSON.stringify('production'),__GM_EP__:JSON.stringify(localIcons)},
  plugins: [vue(), tailwind(), {
    name:'gm-token-scope',
    enforce:'post',
    generateBundle(_, bundle) {
      for (const out of Object.values(bundle)) if (out.fileName.endsWith('.css')) {
        // GM 业务样式使用完整颜色，Vben 同名变量使用 HSL 分量。
        out.source=String(out.source).replace(/--(border|accent|success|warning|primary|input|header|sidebar|background|menu)(?![\w-])/g,'--vben-$1');
      }
    },
  }],
  resolve: {alias: aliases, dedupe:Object.keys(deps)},
  build: {
    target:'es2020', outDir:web, emptyOutDir:false, cssCodeSplit:false,
    lib: {entry:resolve('main.js'), name:'GmAdmin', formats:['iife'], fileName:()=> 'js/vben-admin.js',cssFileName:'css/vben-admin'},
    rolldownOptions: {output:{banner:'/*! Vue Vben Admin 5.8.0 | MIT | see Vben-LICENSE.txt */'}},
  }
});
