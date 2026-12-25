cask "slightshot" do
  version "1.8.0"
  sha256 "3d1d9cb07f52e3e424aaa7351a3f96c0176476de13359ff2657ec904274d72f9"

  url "https://github.com/jmpijll/slightshot/releases/download/v#{version}/Slightshot-#{version}.dmg"
  name "Slightshot"
  desc "Native screenshot and screen recording app"
  homepage "https://github.com/jmpijll/slightshot"

  livecheck do
    url :url
    strategy :github_latest
  end

  depends_on arch: :arm64
  depends_on macos: :sequoia

  app "Slightshot.app"

  uninstall quit: "com.jmpijll.slightshot"

  zap trash: [
    "~/Library/Caches/com.jmpijll.slightshot",
    "~/Library/HTTPStorages/com.jmpijll.slightshot",
    "~/Library/Preferences/com.jmpijll.slightshot.plist",
    "~/Library/Saved Application State/com.jmpijll.slightshot.savedState",
  ]
end
