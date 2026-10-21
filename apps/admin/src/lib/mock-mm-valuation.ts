import type { MarketMakerValuationPreview } from "./admin-types";

// No independent provider evidence exists in the browser fixture. Match the live unavailable response.
export const mockMarketMakerValuation = (): MarketMakerValuationPreview => ({
  available: false, error: "mm_model_insufficient_data", valuation: null,
});
