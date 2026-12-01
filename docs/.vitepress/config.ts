import { defineConfig } from 'vitepress';
import { withMermaid } from 'vitepress-plugin-mermaid';

export default withMermaid(
  defineConfig({
    title: 'ValheimJS',
    description: 'Server and client TypeScript scripting for Valheim',
    base: '/ValheimJS/',
    cleanUrls: true,
    lastUpdated: true,

    head: [
      ['link', { rel: 'icon', type: 'image/svg+xml', href: '/ValheimJS/favicon.svg' }]
    ],

    themeConfig: {
      logo: '/logo.svg',

      search: {
        provider: 'local'
      },

      outline: {
        level: [2, 3]
      },

      editLink: {
        pattern: 'https://github.com/Therosin/ValheimJS/edit/main/docs/:path',
        text: 'Edit this page on GitHub'
      },

      socialLinks: [
        { icon: 'github', link: 'https://github.com/Therosin/ValheimJS' }
      ],

      footer: {
        message: 'ValheimJS Documentation · JS API v1',
        copyright: 'Released under the repository license'
      },

      nav: [
        { text: 'Guide', link: '/guide/', activeMatch: '/guide/' },
        { text: 'NPCs & AI', link: '/npc/', activeMatch: '/npc/' },
        { text: 'API Reference', link: '/api/', activeMatch: '/api/' },
        { text: 'Runtime', link: '/runtime/', activeMatch: '/runtime/' }
      ],

      sidebar: {
        '/guide/': [
          {
            text: 'Essentials',
            items: [
              { text: 'Introduction', link: '/guide/' },
              { text: 'Getting Started', link: '/guide/getting-started' },
              { text: 'Plugin Anatomy', link: '/guide/plugin-anatomy' },
              { text: 'Process Branches', link: '/guide/process-branches' }
            ]
          },
          {
            text: 'Players & Server',
            items: [
              { text: 'Chat Commands', link: '/guide/chat-commands' },
              { text: 'Accounts & Permissions', link: '/guide/accounts' },
              { text: 'Server Management', link: '/guide/management' },
              { text: 'Networking & Sync', link: '/guide/networking' }
            ]
          },
          {
            text: 'Client & External APIs',
            items: [
              { text: 'Declarative UI', link: '/guide/ui' },
              { text: 'Keyboard Input', link: '/guide/keyboard' },
              { text: 'Web Requests', link: '/guide/web' },
              { text: 'Language Models', link: '/guide/llm' }
            ]
          },
          {
            text: 'Ship & Debug',
            items: [
              { text: 'Recipes', link: '/guide/recipes' },
              { text: 'Publishing', link: '/guide/publishing' },
              { text: 'Troubleshooting', link: '/guide/troubleshooting' }
            ]
          }
        ],

        '/npc/': [
          {
            text: 'NPCs & AI',
            items: [
              { text: 'Overview & Spawning', link: '/npc/' },
              { text: 'Perception & Memory', link: '/npc/perception-and-memory' },
              { text: 'Actions & Crafting', link: '/npc/actions-and-crafting' },
              { text: 'Behaviour Trees', link: '/npc/behaviour-trees' },
              { text: 'Planning & Utility AI', link: '/npc/planning' },
              { text: 'Examples & Debugging', link: '/npc/examples' }
            ]
          }
        ],

        '/api/': [
          {
            text: 'API Reference',
            items: [
              { text: 'Overview & Helpers', link: '/api/' },
              { text: 'Game, World & Players', link: '/api/world-and-players' },
              { text: 'NPCs, AI & Signals', link: '/api/npc-and-ai' },
              { text: 'Networking, Commands & Accounts', link: '/api/networking-and-commands' },
              { text: 'Client UI, Input & Storage', link: '/api/client-and-storage' }
            ]
          }
        ],

        '/runtime/': [
          {
            text: 'Runtime Internals',
            items: [
              { text: 'Ownership & Limits', link: '/runtime/' },
              { text: 'Contracts', link: '/runtime/contracts' },
              { text: 'Engine Contract', link: '/runtime/engine-contract' },
              { text: 'Hook Map', link: '/runtime/hook-map' },
              { text: 'C# RPC Bus', link: '/runtime/rpc-bus' },
              { text: 'API Roadmap', link: '/runtime/roadmap' }
            ]
          }
        ]
      }
    },

    mermaid: {}
  })
);
