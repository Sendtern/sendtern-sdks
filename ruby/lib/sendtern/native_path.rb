module Sendtern
  module NativePath
    def self.validate(path)
      unless path.is_a?(String) && path.ascii_only? && !path.match?(/[^\x21-\x7e]|[#\\]|%(?![a-f0-9]{2})/i)
        raise ArgumentError, "Expected a native Sendtern API path with encoded query parameters"
      end

      pathname = path.partition("?").first
      unless pathname.match?(%r{\A/(?:emails|test/emails|receiving/emails|templates|suppressions|domains|api-keys|events)(?:/|\z)}) &&
          !pathname.match?(%r{//|(?:\A|/)\.{1,2}(?:/|\z)|%(?:2e|2f|5c)}i)
        raise ArgumentError, "Expected a native Sendtern API path"
      end
    end
  end
end
