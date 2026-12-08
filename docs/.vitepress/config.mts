import { defineConfig } from "vitepress";

const githubPages = process.env.PHONE_STAGE_GITHUB_PAGES === "1";
const base = githubPages ? "/phone-stage/" : "/";

export default defineConfig({
  lang: "zh-CN",
  title: "手机同屏",
  description: "把多台手机的画面放进同一个 Windows 演示窗口。",
  base,
  head: [
    ["link", { rel: "icon", type: "image/png", href: `${base}phone-stage.png` }],
    [
      "script",
      {
        defer: "",
        src: "https://analytics.msfpswlai.cn/script.js",
        "data-website-id": "0cfcb149-4159-457d-95e1-a08e262617ab",
      },
    ],
  ],
  transformPageData({ relativePath, frontmatter }) {
    if (githubPages && relativePath === "index.md") {
      frontmatter.hero.actions[0].link =
        "https://github.com/yinzhenCoder/phone-stage/releases/latest/download/PhoneStage-Desktop-Setup.exe";
    }
  },
  themeConfig: {
    logo: "/phone-stage.png",
    nav: [
      { text: "使用指南", link: "/guide" },
      { text: "下载中心", link: "https://msfpswlai.cn/downloads/" },
      { text: "主站", link: "https://msfpswlai.cn/" },
    ],
    socialLinks: [
      { icon: "github", link: "https://github.com/yinzhenCoder/phone-stage" },
    ],
    outline: { label: "本页内容" },
    returnToTopLabel: "返回顶部",
    darkModeSwitchLabel: "切换深色模式",
    footer: { message: "手机同屏 · PhoneStage" },
  },
});
