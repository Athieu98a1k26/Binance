import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  // Build standalone để deploy bằng Node runtime (giống Ecosystem).
  output: "standalone",
  reactStrictMode: true,
};

export default nextConfig;
