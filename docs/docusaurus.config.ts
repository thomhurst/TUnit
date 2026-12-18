import { themes as prismThemes } from 'prism-react-renderer';
import type { Config } from '@docusaurus/types';
import type * as Preset from '@docusaurus/preset-classic';

const config: Config = {
  title: 'TUnit',
  tagline: 'Fast, modern .NET testing',
  favicon: 'img/tunit-favicon.svg',

  // Set the production url of your site here
  url: 'https://tunit.dev',
  // Set the /<baseUrl>/ pathname under which your site is served
  // For GitHub pages deployment, it is often '/<projectName>/'
  baseUrl: '/',

  // GitHub pages deployment config.
  // If you aren't using GitHub pages, you don't need these.
  organizationName: 'thomhurst', // Usually your GitHub org/user name.
  projectName: 'TUnit', // Usually your repo name.

  deploymentBranch: 'gh-pages',

  onBrokenLinks: 'throw',
  onBrokenAnchors: 'throw',

  // Even if you don't use internationalization, you can use this field to set
  // useful metadata like html lang. For example, if your site is Chinese, you
  // may want to replace "en" with "zh-Hans".
  i18n: {
    defaultLocale: 'en',
    locales: ['en'],
  },

  plugins: [
    '@signalwire/docusaurus-plugin-llms-txt',
  ],

  headTags: [
    {
      tagName: 'script',
      attributes: {},
      innerHTML: `window.tlumaConfig = {
  source: "thomhurst/tunit",
  theme: "auto",
  brandColor: "green",
  button: "bottom-right",
  welcomePulse: true,
  edgePadding: "1rem",
  autoOpen: false,
  desktopFullscreenByDefault: false
};`,
    },
  ],

  scripts: [
    {
      src: 'https://tluma.ai/widget.js',
      async: true,
    },
  ],

  presets: [
    [
      'classic',
      {
        docs: {
          sidebarPath: './sidebars.ts',
          admonitions: {
            keywords: ['performance', 'from-xunit', 'from-nunit', 'from-mstest'],
          },
        },
        // blog: {
        //   showReadingTime: true,
        //   // Please change this to your repo.
        //   // Remove this to remove the "edit this page" links.
        //   editUrl:
        //     'https://github.com/facebook/docusaurus/tree/main/packages/create-docusaurus/templates/shared/',
        // },
        theme: {
          customCss: './src/css/custom.css',
        },
      } satisfies Preset.Options,
    ],
  ],

  markdown: {
    mermaid: true,
    hooks: {
      onBrokenMarkdownLinks: 'throw',
    },
  },
  themes: ['@docusaurus/theme-mermaid'],

  themeConfig: {
    mermaid: {
      options: {
        // Default is 200px, which wraps most labels onto 4-5 lines and turns
        // flowcharts into unreadably narrow, very tall diagrams.
        flowchart: {
          wrappingWidth: 400,
        },
      },
    },
    algolia: {
      // The application ID provided by Algolia
      appId: 'RLNKZO4OTO',

      apiKey: 'a15e3e91bf0e4b10394321db84a1b658',

      indexName: 'tunit',
    },
    image: 'img/tunit-social-card.png',
    navbar: {
      title: 'TUnit',
      logo: {
        alt: 'TUnit Logo',
        src: 'img/tunit-favicon.svg',
      },
      items: [
        {
          type: 'docSidebar',
          sidebarId: 'docs',
          position: 'left',
          label: 'Docs',
        },
        {
          to: '/docs/benchmarks',
          label: 'Benchmarks',
          position: 'left',
        },
        {
          type: 'dropdown',
          label: 'Community',
          position: 'left',
          items: [
            {href: 'https://github.com/thomhurst/TUnit/issues', label: 'Issues'},
            {href: 'https://github.com/thomhurst/TUnit/discussions', label: 'Discussions'},
          ],
        },
        {
          href: 'https://tomlonghurst.dev/',
          label: 'More by Tom',
          position: 'left',
        },
        {
          href: 'https://github.com/sponsors/thomhurst',
          label: 'Sponsor',
          className: 'navbar-sponsor',
          position: 'right',
        },
        {
          href: 'https://www.nuget.org/packages/TUnit',
          label: 'NuGet',
          position: 'right',
        },
        {
          href: 'https://github.com/thomhurst/TUnit',
          label: 'GitHub',
          position: 'right',
        },
      ],
    },
    footer: {
      style: 'dark',
      links: [
        {
          title: 'Docs',
          items: [
            {
              label: 'Docs',
              to: '/docs/intro',
            },
          ],
        },
        {
          title: 'Community',
          items: [
            {
              label: 'Stack Overflow',
              href: 'https://stackoverflow.com/questions/tagged/tunit',
            },
            {
              label: 'Discussions',
              href: 'https://github.com/thomhurst/TUnit/discussions',
            },
          ],
        },
        {
          title: 'More',
          items: [
            // {
            //   label: 'Blog',
            //   to: '/blog',
            // },
            {
              label: 'GitHub',
              href: 'https://github.com/thomhurst/TUnit',
            },
            {
              label: 'NuGet',
              href: 'https://www.nuget.org/packages/TUnit',
            },
          ],
        },
        {
          title: 'More libraries',
          items: [
            {
              label: 'ModularPipelines',
              href: 'https://modularpipelines.tomlonghurst.dev/',
            },
            {
              label: 'Respire',
              href: 'https://respire.tomlonghurst.dev/',
            },
            {
              label: 'Kevlar',
              href: 'https://kevlar.tomlonghurst.dev/',
            },
            {
              label: 'Dekaf',
              href: 'https://dekaf.tomlonghurst.dev/',
            },
            {
              label: 'BDTest',
              href: 'https://bdtest.tomlonghurst.dev/',
            },
            {
              label: 'All projects',
              href: 'https://tomlonghurst.dev/',
            },
          ],
        },
      ],
      copyright: `Copyright © ${new Date().getFullYear()} Tom Longhurst. Built with Docusaurus.`,
    },
    prism: {
      additionalLanguages: ['csharp', 'powershell', 'fsharp'],
      theme: prismThemes.github,
      darkTheme: prismThemes.dracula,
    },
  } satisfies Preset.ThemeConfig,
};

export default config;
