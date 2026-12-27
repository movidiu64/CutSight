import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

const github = 'https://github.com/movidiu64/CutSight';
const group = (label, ro, items) => ({ label, translations: { ro }, items });

export default defineConfig({
  site: 'https://movidiu64.github.io',
  base: '/CutSight',
  trailingSlash: 'always',
  integrations: [
    starlight({
      title: 'CutSight',
      description: 'G-code simulator for 3-axis milling, turning and wire EDM, in Notepad++ or with its own editor.',
      logo: { src: './src/assets/logo.svg' },
      favicon: '/favicon.svg',
      social: [{ icon: 'github', label: 'GitHub', href: github }],
      editLink: { baseUrl: `${github}/edit/main/site/` },
      defaultLocale: 'root',
      locales: {
        root: { label: 'English', lang: 'en' },
        ro: { label: 'Română', lang: 'ro' },
      },
      customCss: [
        '@fontsource/barlow/latin-400.css',
        '@fontsource/barlow/latin-ext-400.css',
        '@fontsource/barlow/latin-600.css',
        '@fontsource/barlow/latin-ext-600.css',
        '@fontsource-variable/jetbrains-mono/index.css',
        './src/styles/site.css',
      ],
      components: { Hero: './src/components/Hero.astro', Footer: './src/components/Footer.astro' },
      sidebar: [
        group('Start', 'Început', [
          { slug: 'start/install' },
          { slug: 'start/first-program' },
          { slug: 'start/updates' },
        ]),
        group('Use', 'Folosire', [
          { slug: 'use/view' },
          { slug: 'use/notepad' },
          { slug: 'use/editor' },
          { slug: 'use/simulation' },
          { slug: 'use/messages' },
          { slug: 'use/measure' },
          { slug: 'use/tools' },
          { slug: 'use/turning' },
          { slug: 'use/wire' },
        ]),
        group('Reference', 'Referință', [
          { slug: 'reference/settings-in-comments' },
          { slug: 'reference/ai-programs' },
          { slug: 'reference/limits' },
        ]),
        group('Controls', 'Comenzi numerice', [
          { slug: 'controls' },
          { slug: 'controls/fanuc-mill' },
          { slug: 'controls/haas-mill' },
          { slug: 'controls/heidenhain-iso' },
          { slug: 'controls/philips-432' },
          { slug: 'controls/linuxcnc' },
          { slug: 'controls/fanuc-lathe' },
          { slug: 'controls/haas-lathe' },
          { slug: 'controls/sodick-wire' },
          { slug: 'controls/charmilles-wire' },
          { slug: 'controls/fanuc-wire' },
        ]),
      ],
    }),
  ],
});
