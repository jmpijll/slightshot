cask "slightshot" do
  version "1.7.1"
  sha256 "f7c1ee00ec268ab229165d2bdc11041c1be7e871b0f32b28087fcca16fa8de0e"

  url "https://github.com/jmpijll/slightshot/releases/download/v#{version}/Slightshot-#{version}.dmg"
  name "Slightshot"
  desc "Native screenshot and screen recording app"
  homepage "https://github.com/jmpijll/slightshot"

  livecheck do
    url :url
    strategy :github_latest
  end

  depends_on arch: :arm64
  depends_on macos: ">= :sequoia"

  app "Slightshot.app"

  uninstall quit: "com.jmpijll.slightshot"

  zap trash: [
    "~/Library/Caches/com.jmpijll.slightshot",
    "~/Library/HTTPStorages/com.jmpijll.slightshot",
    "~/Library/Preferences/com.jmpijll.slightshot.plist",
    "~/Library/Saved Application State/com.jmpijll.slightshot.savedState",
  ]
end
